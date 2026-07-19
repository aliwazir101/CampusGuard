using CampusGuard.Core.Domain.Entities;

namespace CampusGuard.Core.Application.Hardware;

/// <summary>
/// Every way a presented credential can be judged. Only Valid may
/// proceed toward a Grant; everything else must end in Review (unknown)
/// or Reject (known-but-invalid), decided by RecordAccessEvent.
/// </summary>
public enum CredentialCheckResult
{
    Valid,
    Unknown,      // no such credential enrolled
    Unassigned,   // credential exists but is not linked to a person
    Revoked,      // status is not Active
    NotYetValid,  // before ValidFrom
    Expired       // after ValidTo
}

/// <summary>
/// Decides whether a presented credential is currently usable. PURE
/// function of the credential row and the clock - no database, no
/// hardware - so the entire rule set is exhaustively unit-tested
/// (mirrors DoorAccessPolicy). Checks run in order and the first
/// failure wins: existence, assignment, status, validity window.
/// The window is inclusive: a card is valid AT ValidFrom and AT ValidTo.
/// </summary>
public static class CredentialPolicy
{
    public static CredentialCheckResult Evaluate(Credential? credential, DateTime nowUtc)
    {
        if (credential is null)
            return CredentialCheckResult.Unknown;

        if (!credential.PersonId.HasValue)
            return CredentialCheckResult.Unassigned;

        if (!string.Equals(credential.Status, "Active", StringComparison.OrdinalIgnoreCase))
            return CredentialCheckResult.Revoked;

        if (nowUtc < credential.ValidFrom)
            return CredentialCheckResult.NotYetValid;

        if (nowUtc > credential.ValidTo)
            return CredentialCheckResult.Expired;

        return CredentialCheckResult.Valid;
    }
}
