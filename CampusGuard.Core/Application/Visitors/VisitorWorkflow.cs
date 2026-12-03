using System.Security.Cryptography;
using CampusGuard.Core.Domain.Entities;

namespace CampusGuard.Core.Application.Visitors;

public sealed record VisitorTransitionDecision(bool Allowed, string Reason)
{
    public static VisitorTransitionDecision Allow(string reason = "Allowed") => new(true, reason);
    public static VisitorTransitionDecision Deny(string reason) => new(false, reason);
}

/// <summary>
/// Pure visitor lifecycle rules. Approval, pass state and physical visit
/// state are kept separate so revocation/expiry never fabricates checkout.
/// </summary>
public static class VisitorWorkflow
{
    public const string Expected = "Expected";
    public const string CheckedIn = "Checked In";
    public const string CheckedOut = "Checked Out";
    public const string Rejected = "Rejected";
    public const string Cancelled = "Cancelled";

    public const string ApprovalPending = "Pending";
    public const string ApprovalApproved = "Approved";
    public const string ApprovalRejected = "Rejected";

    public const string PassNotIssued = "Not Issued";
    public const string PassIssued = "Issued";
    public const string PassActive = "Active";
    public const string PassExpired = "Expired";
    public const string PassRevoked = "Revoked";
    public const string PassCompleted = "Completed";

    public static bool CanApprove(Visitor visitor) =>
        visitor.Status == Expected && visitor.ApprovalStatus == ApprovalPending;

    public static bool CanReject(Visitor visitor) => CanApprove(visitor);

    public static bool CanRevoke(Visitor visitor) =>
        visitor.ApprovalStatus == ApprovalApproved &&
        visitor.Status != CheckedOut &&
        visitor.PassStatus is PassIssued or PassActive or PassExpired;

    public static VisitorTransitionDecision EvaluateCheckIn(
        Visitor visitor,
        DateTime nowUtc,
        string gate)
    {
        if (visitor.Status != Expected)
            return VisitorTransitionDecision.Deny($"Visit is in '{visitor.Status}' state.");
        if (visitor.ApprovalStatus != ApprovalApproved)
            return VisitorTransitionDecision.Deny("Visitor request is not approved.");
        if (visitor.PassStatus != PassIssued)
            return VisitorTransitionDecision.Deny($"Pass is '{visitor.PassStatus}'.");
        if (string.IsNullOrWhiteSpace(visitor.PassCode))
            return VisitorTransitionDecision.Deny("No pass credential is issued.");
        if (visitor.ValidFromUtc.HasValue && nowUtc < visitor.ValidFromUtc.Value)
            return VisitorTransitionDecision.Deny("Pass validity has not started.");
        if (!visitor.ValidUntilUtc.HasValue || nowUtc > visitor.ValidUntilUtc.Value)
            return VisitorTransitionDecision.Deny("Pass has expired.");
        if (!GateMatches(visitor.Gate, gate))
            return VisitorTransitionDecision.Deny("Pass is not valid at this gate.");

        return VisitorTransitionDecision.Allow("Approved visitor pass is valid.");
    }

    public static VisitorTransitionDecision EvaluateCheckOut(Visitor visitor, string? gate = null)
    {
        if (visitor.Status != CheckedIn)
            return VisitorTransitionDecision.Deny($"Visit is in '{visitor.Status}' state.");
        if (!string.IsNullOrWhiteSpace(gate) && !GateMatches(visitor.Gate, gate))
            return VisitorTransitionDecision.Deny("Pass is not valid at this gate.");
        return VisitorTransitionDecision.Allow();
    }

    public static bool IsOverstay(Visitor visitor, DateTime nowUtc) =>
        visitor.Status == CheckedIn &&
        visitor.ValidUntilUtc.HasValue &&
        visitor.ValidUntilUtc.Value < nowUtc;

    public static bool ShouldExpire(Visitor visitor, DateTime nowUtc) =>
        visitor.PassStatus is PassIssued or PassActive &&
        visitor.ValidUntilUtc.HasValue &&
        visitor.ValidUntilUtc.Value < nowUtc;

    public static bool IsTerminal(Visitor visitor) =>
        visitor.Status is CheckedOut or Rejected or Cancelled;

    public static string EffectivePassStatus(Visitor visitor, DateTime nowUtc) =>
        ShouldExpire(visitor, nowUtc) ? PassExpired : visitor.PassStatus;

    public static string BuildPassId(DateTime nowLocal, int fourDigits) =>
        $"VIS-{nowLocal:yyMMdd}-{fourDigits:D4}";

    public static string BuildPassCode()
    {
        Span<byte> bytes = stackalloc byte[10];
        RandomNumberGenerator.Fill(bytes);
        return "VP-" + Convert.ToHexString(bytes);
    }

    public static string NormalizePassCode(string? value) =>
        (value ?? string.Empty).Trim().ToUpperInvariant();

    public static bool GateMatches(string configuredGate, string presentedGate) =>
        !string.IsNullOrWhiteSpace(configuredGate) &&
        !string.IsNullOrWhiteSpace(presentedGate) &&
        string.Equals(configuredGate.Trim(), presentedGate.Trim(), StringComparison.OrdinalIgnoreCase);
}
