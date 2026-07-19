using CampusGuard.Core.Domain.Common;

namespace CampusGuard.Core.Application.Hardware;

/// <summary>
/// The reasons a door is or is not opened - carried into the audit trail
/// so every physical actuation (and every refusal) is explainable.
/// </summary>
public enum DoorDecisionReason
{
    Open,
    BlockedNotAccessEvent,   // camera observation / non-formal event
    BlockedSimulated,        // test / simulated credential - never actuates hardware
    BlockedNotGranted,       // final decision is Reject or Review (incl. mismatch)
    BlockedUnverified,       // verification is not Verified/Correlated
    BlockedNoController       // no valid mapped + connected controller
}

public readonly record struct DoorDecision(bool Open, DoorDecisionReason Reason, string Explanation);

/// <summary>
/// Decides whether a formal access transaction may open a physical door.
/// This is intentionally a PURE function of the FINAL persisted event
/// state - no database, no hardware, no clock - so it can be exhaustively
/// unit-tested and audited. The handler is responsible for reading the
/// final state AFTER correlation and for resolving the mapped controller;
/// it then calls Evaluate and only actuates on <see cref="DoorDecision.Open"/>.
///
/// Safety contract (P0):
///   1. Only formal ACCESS events may ever open a door. Camera
///      observations - the entire VisionWorker facial pipeline - can
///      never actuate hardware.
///   2. The decision must be the FINAL persisted Decision (after
///      correlation), so a card/face mismatch downgraded to Review does
///      not open the door on a stale "Grant".
///   3. Verification must be Verified or Correlated (a bare unverified
///      Grant is not enough).
///   4. Simulated / test transactions never actuate hardware.
///   5. A valid mapped, connected controller must exist - there is no
///      "Door_{CameraId}" convention fallback.
/// Every clause must hold; the first failing clause is reported.
/// </summary>
public static class DoorAccessPolicy
{
    public static DoorDecision Evaluate(
        string? eventClassification,
        string? finalDecision,
        string? verificationLevel,
        bool isSimulated,
        bool hasMappedConnectedController)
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

        if (!(Eq(verificationLevel, VerificationLevel.Verified) ||
              Eq(verificationLevel, VerificationLevel.Correlated)))
            return new(false, DoorDecisionReason.BlockedUnverified,
                $"Verification '{verificationLevel}' is not Verified/Correlated.");

        if (!hasMappedConnectedController)
            return new(false, DoorDecisionReason.BlockedNoController,
                "No valid mapped and connected door controller.");

        return new(true, DoorDecisionReason.Open,
            "Granted, verified/correlated, and mapped to a connected controller.");
    }

    private static bool Eq(string? a, string b) =>
        string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
