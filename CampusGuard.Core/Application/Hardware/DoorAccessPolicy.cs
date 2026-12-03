using CampusGuard.Core.Domain.Common;

namespace CampusGuard.Core.Application.Hardware;

public enum DoorDecisionReason
{
    Open,
    BlockedNotAccessEvent,
    BlockedSimulated,
    BlockedNotGranted,
    BlockedUnverified,
    BlockedCorrelationIncomplete,
    BlockedNoController,
    BlockedSimulatedController
}

public readonly record struct DoorDecision(bool Open, DoorDecisionReason Reason, string Explanation);

/// <summary>
/// Pure last-mile safety policy. It accepts only a FINAL persisted formal
/// access decision. Face-required transactions must be durably terminal as
/// Granted/Correlated; a preliminary card Grant or stale in-memory object is
/// never sufficient. Simulated events and simulated controllers are blocked.
/// </summary>
public static class DoorAccessPolicy
{
    public static DoorDecision Evaluate(
        string? eventClassification,
        string? finalDecision,
        string? verificationLevel,
        bool isSimulated,
        bool hasMappedConnectedController,
        bool controllerIsSimulated = false,
        bool faceVerificationRequired = false,
        string? correlationState = null)
    {
        if (!Eq(eventClassification, EventClassification.Access))
            return new(false, DoorDecisionReason.BlockedNotAccessEvent,
                "Not a formal access event (camera observations never open doors).");

        if (isSimulated)
            return new(false, DoorDecisionReason.BlockedSimulated,
                "Simulated/test transaction - physical door suppressed by policy.");

        if (!Eq(finalDecision, "Grant"))
            return new(false, DoorDecisionReason.BlockedNotGranted,
                $"Final decision is '{finalDecision}', not Grant.");

        if (faceVerificationRequired &&
            !(Eq(correlationState, AccessCorrelationState.Granted) &&
              Eq(verificationLevel, VerificationLevel.Correlated)))
            return new(false, DoorDecisionReason.BlockedCorrelationIncomplete,
                $"Face-required transaction is '{correlationState}/{verificationLevel}', not Granted/Correlated.");

        if (!(Eq(verificationLevel, VerificationLevel.Verified) ||
              Eq(verificationLevel, VerificationLevel.Correlated)))
            return new(false, DoorDecisionReason.BlockedUnverified,
                $"Verification '{verificationLevel}' is not Verified/Correlated.");

        if (!hasMappedConnectedController)
            return new(false, DoorDecisionReason.BlockedNoController,
                "No valid mapped and connected door controller.");

        if (controllerIsSimulated)
            return new(false, DoorDecisionReason.BlockedSimulatedController,
                "Mapped controller is simulated/mock; real relay actuation is blocked.");

        return new(true, DoorDecisionReason.Open,
            "Final persisted grant is eligible for one claimed controller command.");
    }

    private static bool Eq(string? a, string b) =>
        string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
