using CampusGuard.Core.Application.Visitors;
using CampusGuard.Core.Application.Visitors.Commands;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Hardware;
using CampusGuard.Infrastructure.Hardware;
using CampusGuard.Infrastructure.Persistence;
using Microsoft.Extensions.Logging.Abstractions;

namespace CampusGuard.Tests;

public class VisitorLifecycleCompletionTests
{

    private sealed class VisitorDoorAdapter : IDoorControllerAdapter
    {
        public string DeviceId { get; }
        public string DeviceName => DeviceId;
        public bool IsConnected => true;
        public bool IsSimulated => false;
        public int OpenCount { get; private set; }
        public VisitorDoorAdapter(string id) => DeviceId = id;
        public Task<DeviceStatus> GetStatusAsync() => Task.FromResult(DeviceStatus.Online);
        public Task<bool> OpenDoorAsync() { OpenCount++; return Task.FromResult(true); }
        public Task<bool> CloseDoorAsync() => Task.FromResult(true);
    }

    private static ProcessVisitorPassScanCommandHandler Scanner(
        MockFaceDatabase db, out VisitorDoorAdapter door)
    {
        const string gate = "Main Reception Gate";
        const string controller = "VisitorDoor_Main";
        db.SaveCamera(new CameraDevice
        {
            Name = gate,
            Source = "visitor-reader",
            Enabled = true,
            Direction = "Entry",
            Purpose = "RFID",
            OperationalPurpose = "Observation",
            DoorControllerId = controller
        });
        var registry = new MockHardwareRegistry();
        door = new VisitorDoorAdapter(controller);
        registry.RegisterAdapter(door);
        return new ProcessVisitorPassScanCommandHandler(
            db, registry, NullLogger<ProcessVisitorPassScanCommandHandler>.Instance);
    }
    private static RegisterVisitorCommand Request(
        string cnic,
        bool checkInNow = false,
        DateTime? expected = null,
        string passType = "Barcode",
        string? requestedCode = null) => new(
        Name: "Test Visitor",
        Cnic: cnic,
        Phone: "03001234567",
        Organization: "Test Org",
        Purpose: "Official Meeting",
        HostPersonId: 2,
        HostDepartment: "CS",
        Destination: "Admin Block, Reception",
        AllowedArea: "Admin Block reception only",
        Gate: "Main Reception Gate",
        ValidHours: 4,
        PassType: passType,
        RequestedPassCode: requestedCode,
        CheckInNow: checkInNow,
        ExpectedAtLocal: checkInNow ? null : expected ?? DateTime.Now.AddMinutes(5),
        PerformedBy: "operator");

    [Fact]
    public async Task Pre_registration_is_pending_and_has_no_issued_pass()
    {
        var db = new MockFaceDatabase();
        var dto = await new RegisterVisitorCommandHandler(db).Handle(Request("CNIC-PENDING"), default);
        Assert.Equal(VisitorWorkflow.ApprovalPending, dto.ApprovalStatus);
        Assert.Equal(VisitorWorkflow.PassNotIssued, dto.PassStatus);
        Assert.True(string.IsNullOrWhiteSpace(dto.PassCode));
        Assert.Equal(2, dto.HostPersonId);
    }

    [Fact]
    public async Task Reception_checkin_is_explicit_approved_active_visit()
    {
        var db = new MockFaceDatabase();
        var dto = await new RegisterVisitorCommandHandler(db).Handle(
            Request("CNIC-NOW", checkInNow: true), default);
        Assert.Equal(VisitorWorkflow.ApprovalApproved, dto.ApprovalStatus);
        Assert.Equal(VisitorWorkflow.PassActive, dto.PassStatus);
        Assert.Equal(VisitorWorkflow.CheckedIn, dto.Status);
        Assert.False(string.IsNullOrWhiteSpace(dto.PassCode));
    }

    [Fact]
    public async Task Approval_issues_time_bound_pass()
    {
        var db = new MockFaceDatabase();
        var pending = await new RegisterVisitorCommandHandler(db).Handle(Request("CNIC-APPROVE"), default);
        var approved = await new ApproveVisitorCommandHandler(db).Handle(
            new ApproveVisitorCommand(pending.Id, PerformedBy: "admin"), default);
        Assert.Equal(VisitorWorkflow.ApprovalApproved, approved.ApprovalStatus);
        Assert.Equal(VisitorWorkflow.PassIssued, approved.PassStatus);
        Assert.NotEmpty(approved.PassCode);
        Assert.NotNull(approved.ValidFrom);
        Assert.NotNull(approved.ValidUntil);
    }

    [Fact]
    public async Task Rejection_is_terminal_and_never_issues_pass()
    {
        var db = new MockFaceDatabase();
        var pending = await new RegisterVisitorCommandHandler(db).Handle(Request("CNIC-REJECT"), default);
        var rejected = await new RejectVisitorCommandHandler(db).Handle(
            new RejectVisitorCommand(pending.Id, "Host unavailable", "operator"), default);
        Assert.Equal(VisitorWorkflow.Rejected, rejected.Status);
        Assert.Equal(VisitorWorkflow.ApprovalRejected, rejected.ApprovalStatus);
        Assert.Equal(VisitorWorkflow.PassNotIssued, rejected.PassStatus);
    }

    [Fact]
    public async Task Scanner_checkin_and_checkout_follow_real_pass_state()
    {
        var db = new MockFaceDatabase();
        var pending = await new RegisterVisitorCommandHandler(db).Handle(Request("CNIC-SCAN"), default);
        var approved = await new ApproveVisitorCommandHandler(db).Handle(
            new ApproveVisitorCommand(pending.Id, PerformedBy: "admin"), default);
        var scan = Scanner(db, out _);

        var entry = await scan.Handle(new ProcessVisitorPassScanCommand(
            approved.PassCode, approved.Gate, "Entry", "reception"), default);
        Assert.True(entry.Success);
        Assert.Equal(VisitorWorkflow.CheckedIn, entry.Visitor!.Status);

        var exit = await scan.Handle(new ProcessVisitorPassScanCommand(
            approved.PassCode, approved.Gate, "Exit", "reception"), default);
        Assert.True(exit.Success);
        Assert.Equal(VisitorWorkflow.CheckedOut, exit.Visitor!.Status);
    }

    [Fact]
    public async Task Unknown_and_wrong_gate_scans_are_denied()
    {
        var db = new MockFaceDatabase();
        var scan = Scanner(db, out _);
        Assert.False((await scan.Handle(new("UNKNOWN", "Main Reception Gate", "Entry", "op"), default)).Success);

        var pending = await new RegisterVisitorCommandHandler(db).Handle(Request("CNIC-GATE"), default);
        var approved = await new ApproveVisitorCommandHandler(db).Handle(new(pending.Id, PerformedBy: "admin"), default);
        Assert.False((await scan.Handle(new(approved.PassCode, "Service Gate", "Entry", "op"), default)).Success);
    }

    [Fact]
    public async Task Unknown_scan_direction_is_denied_without_mutating_visit()
    {
        var db = new MockFaceDatabase();
        var pending = await new RegisterVisitorCommandHandler(db).Handle(Request("CNIC-DIRECTION"), default);
        var approved = await new ApproveVisitorCommandHandler(db).Handle(
            new ApproveVisitorCommand(pending.Id, PerformedBy: "admin"), default);

        var scan = Scanner(db, out _);
        var result = await scan.Handle(
            new ProcessVisitorPassScanCommand(approved.PassCode, approved.Gate, "Arrive", "operator"), default);

        Assert.False(result.Success);
        var unchanged = db.GetVisitorById(approved.Id)!;
        Assert.Equal(VisitorWorkflow.Expected, unchanged.Status);
        Assert.Equal(VisitorWorkflow.PassIssued, unchanged.PassStatus);
    }

    [Fact]
    public async Task Revoked_active_pass_stays_physically_inside_until_checkout()
    {
        var db = new MockFaceDatabase();
        var active = await new RegisterVisitorCommandHandler(db).Handle(Request("CNIC-REVOKE", true), default);
        var revoked = await new RevokeVisitorPassCommandHandler(db).Handle(
            new RevokeVisitorPassCommand(active.Id, "Security decision", "admin"), default);
        Assert.Equal(VisitorWorkflow.CheckedIn, revoked.Status);
        Assert.Equal(VisitorWorkflow.PassRevoked, revoked.PassStatus);

        var checkout = await new VisitorCheckOutCommandHandler(db).Handle(
            new VisitorCheckOutCommand(active.Id, "operator"), default);
        Assert.Equal(VisitorWorkflow.CheckedOut, checkout.Status);
        Assert.Equal(VisitorWorkflow.PassRevoked, checkout.PassStatus);
    }

    [Fact]
    public async Task Duplicate_active_identity_is_blocked_but_history_allows_new_visit()
    {
        var db = new MockFaceDatabase();
        var handler = new RegisterVisitorCommandHandler(db);
        var first = await handler.Handle(Request("CNIC-DUP", true), default);
        await Assert.ThrowsAsync<ArgumentException>(() => handler.Handle(Request("CNIC-DUP"), default));

        await new VisitorCheckOutCommandHandler(db).Handle(new(first.Id, "operator"), default);
        var second = await handler.Handle(Request("CNIC-DUP"), default);
        Assert.NotEqual(first.Id, second.Id);
    }

    [Fact]
    public void Optimistic_version_rejects_stale_update()
    {
        var db = new MockFaceDatabase();
        var visitor = new CampusGuard.Core.Domain.Entities.Visitor
        {
            PassId = "VIS-VERSION",
            Name = "V",
            Cnic = "CNIC-VERSION",
            HostName = "Host",
            Status = VisitorWorkflow.Expected,
            ApprovalStatus = VisitorWorkflow.ApprovalPending,
            PassStatus = VisitorWorkflow.PassNotIssued
        };
        int id = db.SaveVisitor(visitor);
        var first = db.GetVisitorById(id)!;
        var stale = db.GetVisitorById(id)!;
        first.DecisionNote = "first";
        Assert.True(db.SaveVisitor(first) > 0);
        stale.DecisionNote = "stale";
        Assert.Equal(-1, db.SaveVisitor(stale));
    }

    [Fact]
    public async Task Rfid_pass_uses_operator_scanned_token()
    {
        var db = new MockFaceDatabase();
        var dto = await new RegisterVisitorCommandHandler(db).Handle(
            Request("CNIC-RFID", true, passType: "RFID", requestedCode: "04-aabb-ccdd"), default);
        Assert.Equal("RFID", dto.PassType);
        Assert.Equal("04-AABB-CCDD", dto.PassCode);
        Assert.NotNull(db.GetVisitorByPassCode("04-aabb-ccdd"));
    }

    [Fact]
    public void Sqlite_roundtrip_preserves_lifecycle_and_version()
    {
        string path = Path.Combine(Path.GetTempPath(), $"campusguard-p9a-{Guid.NewGuid():N}.db");
        try
        {
            using var db = new SqliteFaceDatabase(NullLogger<SqliteFaceDatabase>.Instance, path);
            var visitor = new CampusGuard.Core.Domain.Entities.Visitor
            {
                PassId = "VIS-SQLITE",
                PassCode = "VP-A1B2C3D4",
                PassType = "Barcode",
                PassStatus = VisitorWorkflow.PassIssued,
                ApprovalStatus = VisitorWorkflow.ApprovalApproved,
                Name = "SQLite Visitor",
                Cnic = "CNIC-SQLITE",
                HostPersonId = 2,
                HostRegistrationNo = "FAC-102",
                HostName = "Dr Naqeeb",
                AllowedArea = "Reception",
                Gate = "Main Reception Gate",
                Status = VisitorWorkflow.Expected,
                ValidHours = 2,
                ValidFromUtc = DateTime.UtcNow.AddMinutes(-1),
                ValidUntilUtc = DateTime.UtcNow.AddHours(2),
                ApprovedBy = "admin",
                ApprovedUtc = DateTime.UtcNow
            };
            int id = db.SaveVisitor(visitor);
            Assert.True(id > 0);
            var loaded = db.GetVisitorByPassCode("vp-a1b2c3d4")!;
            Assert.Equal(id, loaded.Id);
            Assert.Equal(1, loaded.Version);
            loaded.DecisionNote = "updated";
            Assert.True(db.SaveVisitor(loaded) > 0);
            Assert.Equal(2, db.GetVisitorById(id)!.Version);
        }
        finally
        {
            try { File.Delete(path); } catch { }
            try { File.Delete(path + "-wal"); } catch { }
            try { File.Delete(path + "-shm"); } catch { }
        }
    }
}
