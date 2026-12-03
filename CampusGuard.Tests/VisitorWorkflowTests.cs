using CampusGuard.Core.Application.Visitors;
using CampusGuard.Core.Domain.Entities;

namespace CampusGuard.Tests;

public class VisitorWorkflowTests
{
    private static Visitor Issued(DateTime? from = null, DateTime? until = null) => new()
    {
        Status = VisitorWorkflow.Expected,
        ApprovalStatus = VisitorWorkflow.ApprovalApproved,
        PassStatus = VisitorWorkflow.PassIssued,
        PassCode = "VP-ABCDEF",
        Gate = "Main Gate",
        ValidFromUtc = from ?? DateTime.UtcNow.AddMinutes(-1),
        ValidUntilUtc = until ?? DateTime.UtcNow.AddHours(1)
    };

    [Fact]
    public void Approve_and_reject_only_pending_expected_request()
    {
        var visitor = new Visitor
        {
            Status = VisitorWorkflow.Expected,
            ApprovalStatus = VisitorWorkflow.ApprovalPending
        };
        Assert.True(VisitorWorkflow.CanApprove(visitor));
        Assert.True(VisitorWorkflow.CanReject(visitor));

        visitor.ApprovalStatus = VisitorWorkflow.ApprovalApproved;
        Assert.False(VisitorWorkflow.CanApprove(visitor));
        Assert.False(VisitorWorkflow.CanReject(visitor));
    }

    [Fact]
    public void Checkin_requires_approved_issued_pass()
    {
        var visitor = Issued();
        Assert.True(VisitorWorkflow.EvaluateCheckIn(visitor, DateTime.UtcNow, "Main Gate").Allowed);

        visitor.ApprovalStatus = VisitorWorkflow.ApprovalPending;
        Assert.False(VisitorWorkflow.EvaluateCheckIn(visitor, DateTime.UtcNow, "Main Gate").Allowed);
    }

    [Fact]
    public void Wrong_gate_and_expired_pass_fail_closed()
    {
        var visitor = Issued();
        Assert.False(VisitorWorkflow.EvaluateCheckIn(visitor, DateTime.UtcNow, "Other Gate").Allowed);

        visitor.ValidUntilUtc = DateTime.UtcNow.AddSeconds(-1);
        Assert.False(VisitorWorkflow.EvaluateCheckIn(visitor, DateTime.UtcNow, "Main Gate").Allowed);
    }

    [Fact]
    public void Missing_gate_mapping_or_presented_gate_fails_closed()
    {
        var visitor = Issued();
        visitor.Gate = "";
        Assert.False(VisitorWorkflow.EvaluateCheckIn(visitor, DateTime.UtcNow, "Main Gate").Allowed);

        visitor.Gate = "Main Gate";
        Assert.False(VisitorWorkflow.EvaluateCheckIn(visitor, DateTime.UtcNow, "").Allowed);
    }

    [Fact]
    public void Revoked_pass_never_allows_entry()
    {
        var visitor = Issued();
        visitor.PassStatus = VisitorWorkflow.PassRevoked;
        Assert.False(VisitorWorkflow.EvaluateCheckIn(visitor, DateTime.UtcNow, "Main Gate").Allowed);
    }

    [Fact]
    public void Checkout_only_from_checked_in()
    {
        var visitor = Issued();
        Assert.False(VisitorWorkflow.EvaluateCheckOut(visitor).Allowed);
        visitor.Status = VisitorWorkflow.CheckedIn;
        Assert.True(VisitorWorkflow.EvaluateCheckOut(visitor).Allowed);
    }

    [Fact]
    public void Pass_code_is_opaque_and_normalized()
    {
        string code = VisitorWorkflow.BuildPassCode();
        Assert.StartsWith("VP-", code);
        Assert.True(code.Length >= 20);
        Assert.Equal(code, VisitorWorkflow.NormalizePassCode("  " + code.ToLowerInvariant() + " "));
    }

    [Fact]
    public void BuildPassId_is_date_stamped_and_zero_padded()
    {
        Assert.Equal("VIS-260718-0042",
            VisitorWorkflow.BuildPassId(new DateTime(2026, 7, 18), 42));
    }
}
