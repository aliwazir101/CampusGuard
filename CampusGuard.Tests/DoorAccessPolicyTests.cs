using CampusGuard.Core.Application.Hardware;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;

namespace CampusGuard.Tests;

/// <summary>
/// P0 door-safety contract. Every one of the six mandatory cases from the
/// spec is asserted here against the single pure decision point
/// (DoorAccessPolicy) plus the controller resolver. If any of these fail,
/// a door could open when it must not - so these are the gate on release.
/// </summary>
public class DoorAccessPolicyTests
{
    // Convenience: a fully-valid formal access unless a field is overridden.
    private static DoorDecision Eval(
        string cls = EventClassification.Access,
        string decision = "Grant",
        string ver = VerificationLevel.Verified,
        bool simulated = false,
        bool controller = true)
        => DoorAccessPolicy.Evaluate(cls, decision, ver, simulated, controller);

    // ---- The six mandatory "must not open" cases -----------------------

    [Fact] // 1. camera observation never opens a door
    public void CameraObservation_NeverOpens()
    {
        var d = Eval(cls: EventClassification.Observation, ver: VerificationLevel.Unverified);
        Assert.False(d.Open);
        Assert.Equal(DoorDecisionReason.BlockedNotAccessEvent, d.Reason);
    }

    [Fact] // 2. a card/face mismatch downgraded to Review never opens a door
    public void MismatchReview_NeverOpens()
    {
        var d = Eval(decision: "Review");
        Assert.False(d.Open);
        Assert.Equal(DoorDecisionReason.BlockedNotGranted, d.Reason);
    }

    [Fact] // 3. restricted-area policy failure (forced to Review) never opens a door
    public void RestrictedAreaFailureReview_NeverOpens()
    {
        // The fail-closed handler sets Decision=Review on RA lookup failure;
        // the policy must then refuse regardless of everything else.
        var d = Eval(decision: "Review", ver: VerificationLevel.Correlated);
        Assert.False(d.Open);
        Assert.Equal(DoorDecisionReason.BlockedNotGranted, d.Reason);
    }

    [Fact] // 4. simulated / test events never open a door
    public void Simulated_NeverOpens()
    {
        var d = Eval(simulated: true);
        Assert.False(d.Open);
        Assert.Equal(DoorDecisionReason.BlockedSimulated, d.Reason);
    }

    [Fact] // 5a. an unverified Grant never opens a door
    public void UnverifiedGrant_NeverOpens()
    {
        var d = Eval(ver: VerificationLevel.Unverified);
        Assert.False(d.Open);
        Assert.Equal(DoorDecisionReason.BlockedUnverified, d.Reason);
    }

    [Fact] // 5b. even a valid grant opens nothing when no controller is mapped/connected
    public void GrantedButNoController_NeverOpens()
    {
        var d = Eval(controller: false);
        Assert.False(d.Open);
        Assert.Equal(DoorDecisionReason.BlockedNoController, d.Reason);
    }

    // ---- The "may open" cases ------------------------------------------

    [Fact] // 6. valid formal Granted + Verified + mapped controller opens
    public void GrantedVerifiedMapped_Opens()
    {
        var d = Eval();
        Assert.True(d.Open);
        Assert.Equal(DoorDecisionReason.Open, d.Reason);
    }

    [Fact] // Correlated (face-verified card tap) is also trustworthy enough to open
    public void GrantedCorrelatedMapped_Opens()
    {
        var d = Eval(ver: VerificationLevel.Correlated);
        Assert.True(d.Open);
    }

    [Fact] // Rejected never opens
    public void Rejected_NeverOpens()
    {
        var d = Eval(decision: "Reject");
        Assert.False(d.Open);
        Assert.Equal(DoorDecisionReason.BlockedNotGranted, d.Reason);
    }

    [Fact]
    public void SimulatedController_NeverOpens()
    {
        var d = DoorAccessPolicy.Evaluate(
            EventClassification.Access, "Grant", VerificationLevel.Verified,
            isSimulated: false, hasMappedConnectedController: true,
            controllerIsSimulated: true);
        Assert.False(d.Open);
        Assert.Equal(DoorDecisionReason.BlockedSimulatedController, d.Reason);
    }

    [Fact]
    public void FaceRequired_PreliminaryVerifiedGrant_NeverOpens()
    {
        var d = DoorAccessPolicy.Evaluate(
            EventClassification.Access, "Grant", VerificationLevel.Verified,
            isSimulated: false, hasMappedConnectedController: true,
            controllerIsSimulated: false,
            faceVerificationRequired: true,
            correlationState: AccessCorrelationState.AwaitingFace);
        Assert.False(d.Open);
        Assert.Equal(DoorDecisionReason.BlockedCorrelationIncomplete, d.Reason);
    }

    // ---- Controller resolution (no Door_{CameraId} fallback) -----------

    private static List<CameraDevice> Devices() => new()
    {
        new CameraDevice { Name = "Main Gate Reader", Enabled = true, DoorControllerId = "Controller_MainGate" },
        new CameraDevice { Name = "Lobby CCTV", Enabled = true, DoorControllerId = "" }, // no controller
    };

    [Fact]
    public void Resolver_ReturnsMappedController_ForMappedDevice()
        => Assert.Equal("Controller_MainGate",
            DoorControllerResolver.Resolve(Devices(), "Main Gate Reader"));

    [Fact]
    public void Resolver_ReturnsNull_WhenDeviceHasNoControllerMapped()
        => Assert.Null(DoorControllerResolver.Resolve(Devices(), "Lobby CCTV"));

    [Fact]
    public void Resolver_ReturnsNull_ForUnknownDevice_NoConventionFallback()
        => Assert.Null(DoorControllerResolver.Resolve(Devices(), "Some Other Camera"));

    [Fact]
    public void Resolver_ReturnsNull_ForBlankName()
        => Assert.Null(DoorControllerResolver.Resolve(Devices(), ""));

    [Fact]
    public void Resolver_RejectsDisabledMappedDevice()
    {
        var devices = new[]
        {
            new CameraDevice { Name = "Disabled Reader", Enabled = false, DoorControllerId = "Door_X" }
        };
        Assert.Null(DoorControllerResolver.Resolve(devices, "Disabled Reader"));
    }

    [Theory] // the "opens only its mapped controller" guarantee, end to end
    [InlineData("Main Gate Reader", true)]
    [InlineData("Lobby CCTV", false)]
    [InlineData("Ghost Camera", false)]
    public void OnlyMappedDevice_YieldsAnOpenDecision(string deviceName, bool expectOpen)
    {
        var controllerId = DoorControllerResolver.Resolve(Devices(), deviceName);
        bool controllerReady = controllerId is not null; // a mapped, (assumed connected) controller
        var d = DoorAccessPolicy.Evaluate(
            EventClassification.Access, "Grant", VerificationLevel.Verified,
            isSimulated: false, hasMappedConnectedController: controllerReady);
        Assert.Equal(expectOpen, d.Open);
    }
}
