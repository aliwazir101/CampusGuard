using CampusGuard.Core.Application.AccessProfiles;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Infrastructure.Persistence;

namespace CampusGuard.Tests;

public class AccessProfileTargetIntegrityTests
{
    private static SaveAccessProfileCommand Command(
        List<string> accessPoints,
        bool acknowledgeWildcard = false,
        string name = "Target integrity profile") =>
        new(
            0,
            name,
            "",
            false,
            AccessProfileSubjectType.PersonType,
            null,
            "Student",
            null,
            null,
            100,
            accessPoints,
            new List<int>(),
            new List<AccessScheduleWindowInput>(),
            new List<AccessBlackoutInput>(),
            "u17-1-test",
            AcknowledgeDefaultDenyActivation: false,
            AcknowledgeWildcardTarget: acknowledgeWildcard);

    [Fact]
    public void Catalog_excludes_ordinary_camera_names_and_keeps_formal_targets()
    {
        var devices = new[]
        {
            new CameraDevice
            {
                Name = "Lobby CCTV",
                Enabled = true,
                OperationalPurpose = CameraOperationalPurpose.Observation
            },
            new CameraDevice
            {
                Name = "Main Gate Monitor",
                Enabled = true,
                OperationalPurpose = CameraOperationalPurpose.FaceMonitoring
            },
            new CameraDevice
            {
                Name = "Restricted Camera",
                Enabled = true,
                OperationalPurpose = CameraOperationalPurpose.RestrictedArea
            },
            new CameraDevice
            {
                Name = "Plate Camera",
                Enabled = true,
                OperationalPurpose = CameraOperationalPurpose.Anpr
            },
            new CameraDevice
            {
                Name = "Reader Watcher",
                Enabled = true,
                AssociatedAccessPointId = "Rfid_Gate_1",
                DoorControllerId = "Door_1",
                OperationalPurpose = CameraOperationalPurpose.AccessVerification
            },
            new CameraDevice
            {
                Name = "Face Terminal A",
                Enabled = true,
                IsEntryExitSource = true,
                DoorControllerId = "Door_2",
                OperationalPurpose = CameraOperationalPurpose.FaceAccess
            },
            new CameraDevice
            {
                Name = "Face Terminal Not Formal",
                Enabled = true,
                IsEntryExitSource = false,
                OperationalPurpose = CameraOperationalPurpose.FaceAccess
            },
            new CameraDevice
            {
                Name = "AI Gate A",
                Enabled = true,
                IsEntryExitSource = true,
                OperationalPurpose = CameraOperationalPurpose.AiEntryExit
            }
        };

        List<AccessProfileAccessTargetDto> catalog =
            AccessProfileTargetCatalog.Build(devices);

        Assert.Equal(
            new[] { "AI Gate A", "Face Terminal A", "Rfid_Gate_1" },
            catalog.Select(target => target.TargetKey).ToArray());
        Assert.DoesNotContain(catalog, target => target.TargetKey == "Lobby CCTV");
        Assert.DoesNotContain(catalog, target => target.TargetKey == "Main Gate Monitor");
        Assert.DoesNotContain(catalog, target => target.TargetKey == "Restricted Camera");
        Assert.DoesNotContain(catalog, target => target.TargetKey == "Plate Camera");
        Assert.DoesNotContain(catalog, target => target.TargetKey == "Face Terminal Not Formal");

        AccessProfileAccessTargetDto reader =
            Assert.Single(catalog.Where(target => target.TargetKey == "Rfid_Gate_1"));
        Assert.True(reader.HasDoorController);
        Assert.Equal("Door_1", reader.DoorControllerId);
    }

    [Fact]
    public void Catalog_reports_ambiguous_door_mapping_fail_closed()
    {
        var catalog = AccessProfileTargetCatalog.Build(new[]
        {
            new CameraDevice
            {
                Name = "Watcher A",
                Enabled = true,
                AssociatedAccessPointId = "Rfid_Gate_2",
                DoorControllerId = "Door_A"
            },
            new CameraDevice
            {
                Name = "Watcher B",
                Enabled = true,
                AssociatedAccessPointId = "Rfid_Gate_2",
                DoorControllerId = "Door_B"
            }
        });

        AccessProfileAccessTargetDto target = Assert.Single(catalog);
        Assert.True(target.DoorControllerAmbiguous);
        Assert.False(target.HasDoorController);
        Assert.True(
            target.Warning.Contains(
                "conflict",
                StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Save_rejects_an_ordinary_camera_name_as_access_target()
    {
        var database = new MockFaceDatabase();
        database.SaveCamera(new CameraDevice
        {
            Name = "Lobby CCTV",
            Enabled = true,
            OperationalPurpose = CameraOperationalPurpose.Observation
        });
        var handler = new SaveAccessProfileCommandHandler(database);

        ArgumentException exception = await Assert.ThrowsAsync<ArgumentException>(
            () => handler.Handle(
                Command(new List<string> { "Lobby CCTV" }),
                CancellationToken.None));

        Assert.Contains("non-controlled", exception.Message);
        Assert.Empty(database.GetAccessProfiles());
    }

    [Fact]
    public async Task Save_accepts_an_explicit_reader_access_point()
    {
        var database = new MockFaceDatabase();
        database.SaveCamera(new CameraDevice
        {
            Name = "Main Gate Watcher",
            Enabled = true,
            AssociatedAccessPointId = "Rfid_Main_Gate",
            OperationalPurpose = CameraOperationalPurpose.AccessVerification
        });
        var handler = new SaveAccessProfileCommandHandler(database);

        int id = await handler.Handle(
            Command(new List<string> { "Rfid_Main_Gate" }),
            CancellationToken.None);

        Assert.True(id > 0);
        Assert.Contains(
            database.GetAccessProfileTargets(id),
            target => target.TargetKey == "Rfid_Main_Gate");
    }

    [Fact]
    public async Task Save_wildcard_requires_separate_explicit_acknowledgement()
    {
        var database = new MockFaceDatabase();
        var handler = new SaveAccessProfileCommandHandler(database);

        InvalidOperationException exception =
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => handler.Handle(
                    Command(new List<string> { "*" }),
                    CancellationToken.None));

        Assert.Contains("explicit acknowledgement", exception.Message);
        Assert.Empty(database.GetAccessProfiles());
    }

    [Fact]
    public async Task Save_wildcard_cannot_be_combined_with_specific_target()
    {
        var database = new MockFaceDatabase();
        database.SaveCamera(new CameraDevice
        {
            Name = "Watcher",
            Enabled = true,
            AssociatedAccessPointId = "Rfid_Gate_3"
        });
        var handler = new SaveAccessProfileCommandHandler(database);

        ArgumentException exception = await Assert.ThrowsAsync<ArgumentException>(
            () => handler.Handle(
                Command(
                    new List<string> { "*", "Rfid_Gate_3" },
                    acknowledgeWildcard: true),
                CancellationToken.None));

        Assert.Contains("cannot be combined", exception.Message);
        Assert.Empty(database.GetAccessProfiles());
    }

    [Fact]
    public async Task Save_wildcard_succeeds_after_explicit_acknowledgement()
    {
        var database = new MockFaceDatabase();
        var handler = new SaveAccessProfileCommandHandler(database);

        int id = await handler.Handle(
            Command(
                new List<string> { "*" },
                acknowledgeWildcard: true),
            CancellationToken.None);

        Assert.True(id > 0);
        Assert.Contains(
            database.GetAccessProfileTargets(id),
            target => target.TargetKey == "*");
    }
}
