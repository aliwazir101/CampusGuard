using CampusGuard.Core.Application.Visitors;

namespace CampusGuard.Tests;

/// <summary>
/// VisitorWorkflow is the pure rulebook for the reception desk:
/// Expected -> Checked In -> Checked Out, and nothing else. These tests
/// pin every transition and the pass-id format.
/// </summary>
public class VisitorWorkflowTests
{
    [Theory]
    [InlineData(VisitorWorkflow.Expected, true)]
    [InlineData(VisitorWorkflow.CheckedIn, false)]
    [InlineData(VisitorWorkflow.CheckedOut, false)]
    public void CanCheckIn_OnlyFromExpected(string status, bool expected)
    {
        Assert.Equal(expected, VisitorWorkflow.CanCheckIn(status));
    }

    [Theory]
    [InlineData(VisitorWorkflow.CheckedIn, true)]
    [InlineData(VisitorWorkflow.Expected, false)]
    [InlineData(VisitorWorkflow.CheckedOut, false)]
    public void CanCheckOut_OnlyFromCheckedIn(string status, bool expected)
    {
        Assert.Equal(expected, VisitorWorkflow.CanCheckOut(status));
    }

    [Fact]
    public void BuildPassId_IsDateStampedAndZeroPadded()
    {
        var pass = VisitorWorkflow.BuildPassId(new DateTime(2026, 7, 18, 14, 30, 0), 42);
        Assert.Equal("VIS-260718-0042", pass);

        var maxPass = VisitorWorkflow.BuildPassId(new DateTime(2026, 12, 31), 9999);
        Assert.Equal("VIS-261231-9999", maxPass);
    }
}
