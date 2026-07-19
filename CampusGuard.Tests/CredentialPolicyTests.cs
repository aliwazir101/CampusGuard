using CampusGuard.Core.Application.Hardware;
using CampusGuard.Core.Domain.Entities;
using Xunit;

namespace CampusGuard.Tests;

/// <summary>
/// CredentialPolicy is the single decision point for whether a
/// presented card/fob is usable. Checks run in order and the first
/// failure wins: existence, assignment, status, validity window
/// (inclusive at both ends).
/// </summary>
public class CredentialPolicyTests
{
    private static readonly DateTime Now = new(2026, 7, 18, 12, 0, 0, DateTimeKind.Utc);

    private static Credential Make(
        int? personId = 1,
        string status = "Active",
        DateTime? validFrom = null,
        DateTime? validTo = null) => new()
        {
            Id = 7,
            CredentialId = "CARD-0007",
            PersonId = personId,
            Status = status,
            ValidFrom = validFrom ?? Now.AddDays(-30),
            ValidTo = validTo ?? Now.AddDays(30)
        };

    [Fact]
    public void Assigned_active_inside_window_is_valid()
        => Assert.Equal(CredentialCheckResult.Valid, CredentialPolicy.Evaluate(Make(), Now));

    [Fact]
    public void Missing_credential_is_unknown()
        => Assert.Equal(CredentialCheckResult.Unknown, CredentialPolicy.Evaluate(null, Now));

    [Fact]
    public void Unassigned_credential_never_validates()
        => Assert.Equal(CredentialCheckResult.Unassigned,
            CredentialPolicy.Evaluate(Make(personId: null), Now));

    [Fact]
    public void Non_active_status_is_revoked()
        => Assert.Equal(CredentialCheckResult.Revoked,
            CredentialPolicy.Evaluate(Make(status: "Revoked"), Now));

    [Fact]
    public void Status_check_is_case_insensitive()
        => Assert.Equal(CredentialCheckResult.Valid,
            CredentialPolicy.Evaluate(Make(status: "active"), Now));

    [Fact]
    public void Before_window_is_not_yet_valid()
        => Assert.Equal(CredentialCheckResult.NotYetValid,
            CredentialPolicy.Evaluate(Make(validFrom: Now.AddDays(1)), Now));

    [Fact]
    public void After_window_is_expired()
        => Assert.Equal(CredentialCheckResult.Expired,
            CredentialPolicy.Evaluate(Make(validTo: Now.AddDays(-1)), Now));

    [Fact]
    public void Window_is_inclusive_at_valid_to()
        => Assert.Equal(CredentialCheckResult.Valid,
            CredentialPolicy.Evaluate(Make(validTo: Now), Now));

    [Fact]
    public void Window_is_inclusive_at_valid_from()
        => Assert.Equal(CredentialCheckResult.Valid,
            CredentialPolicy.Evaluate(Make(validFrom: Now), Now));

    [Fact]
    public void Unassigned_wins_over_revoked_first_failure_first()
        => Assert.Equal(CredentialCheckResult.Unassigned,
            CredentialPolicy.Evaluate(Make(personId: null, status: "Revoked"), Now));
}

/// <summary>
/// P1 extension of DoorControllerResolver: reader ids (e.g. Rfid_Gate_1)
/// are not camera rows, so the WATCHER camera configured with
/// AssociatedAccessPointId == reader id carries the door controller for
/// that access point. Ambiguity must resolve to null - never guess
/// which relay to fire.
/// </summary>
public class DoorControllerResolverAccessPointTests
{
    private static CameraDevice Cam(
        string name,
        string door = "",
        string watches = "") => new()
        {
            Name = name,
            Source = "0",
            DoorControllerId = door,
            AssociatedAccessPointId = watches
        };

    [Fact]
    public void Reader_maps_through_its_single_watcher()
    {
        var devices = new[]
        {
            Cam("Cam_Gate_1", door: "Door_Cam_Gate_1", watches: "Rfid_Gate_1"),
            Cam("Cam_Office_2")
        };

        Assert.Equal("Door_Cam_Gate_1", DoorControllerResolver.Resolve(devices, "Rfid_Gate_1"));
    }

    [Fact]
    public void Two_watchers_naming_different_controllers_is_ambiguous_null()
    {
        var devices = new[]
        {
            Cam("Cam_A", door: "Door_A", watches: "Rfid_Gate_1"),
            Cam("Cam_B", door: "Door_B", watches: "Rfid_Gate_1")
        };

        Assert.Null(DoorControllerResolver.Resolve(devices, "Rfid_Gate_1"));
    }

    [Fact]
    public void Duplicate_watchers_naming_the_same_controller_collapse_and_map()
    {
        var devices = new[]
        {
            Cam("Cam_A", door: "Door_Cam_Gate_1", watches: "Rfid_Gate_1"),
            Cam("Cam_B", door: "door_cam_gate_1", watches: "Rfid_Gate_1")
        };

        Assert.Equal("Door_Cam_Gate_1", DoorControllerResolver.Resolve(devices, "Rfid_Gate_1"));
    }

    [Fact]
    public void Own_device_row_wins_over_watcher_mapping()
    {
        var devices = new[]
        {
            Cam("Face_Terminal_1", door: "Door_Terminal"),
            Cam("Cam_A", door: "Door_Other", watches: "Face_Terminal_1")
        };

        Assert.Equal("Door_Terminal", DoorControllerResolver.Resolve(devices, "Face_Terminal_1"));
    }

    [Fact]
    public void Watcher_without_a_controller_maps_nothing()
    {
        var devices = new[] { Cam("Cam_A", watches: "Rfid_Gate_1") };

        Assert.Null(DoorControllerResolver.Resolve(devices, "Rfid_Gate_1"));
    }

    [Fact]
    public void Own_row_with_empty_controller_falls_through_to_watcher()
    {
        var devices = new[]
        {
            Cam("Face_Terminal_1"),
            Cam("Cam_A", door: "Door_Via_Watcher", watches: "Face_Terminal_1")
        };

        Assert.Equal("Door_Via_Watcher", DoorControllerResolver.Resolve(devices, "Face_Terminal_1"));
    }
}
