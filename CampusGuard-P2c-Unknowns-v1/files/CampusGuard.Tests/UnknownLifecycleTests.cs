using CampusGuard.Core.Application.Unknowns;

namespace CampusGuard.Tests;

/// <summary>
/// UnknownLifecycle is the pure rulebook for the unknown-face review
/// queue: New -> Flagged/Dismissed/Enrolled, with Unflag and Reopen as
/// the only ways back. These tests pin every transition gate.
/// </summary>
public class UnknownLifecycleTests
{
    [Theory]
    [InlineData(UnknownLifecycle.New, true)]
    [InlineData(UnknownLifecycle.Flagged, true)]
    [InlineData(UnknownLifecycle.Dismissed, false)]
    [InlineData(UnknownLifecycle.Enrolled, false)]
    public void CanDismiss_FromNewOrFlaggedOnly(string status, bool expected)
        => Assert.Equal(expected, UnknownLifecycle.CanDismiss(status));

    [Theory]
    [InlineData(UnknownLifecycle.New, true)]
    [InlineData(UnknownLifecycle.Flagged, false)]
    [InlineData(UnknownLifecycle.Dismissed, false)]
    [InlineData(UnknownLifecycle.Enrolled, false)]
    public void CanFlag_FromNewOnly(string status, bool expected)
        => Assert.Equal(expected, UnknownLifecycle.CanFlag(status));

    [Theory]
    [InlineData(UnknownLifecycle.Flagged, true)]
    [InlineData(UnknownLifecycle.New, false)]
    [InlineData(UnknownLifecycle.Dismissed, false)]
    [InlineData(UnknownLifecycle.Enrolled, false)]
    public void CanUnflag_FromFlaggedOnly(string status, bool expected)
        => Assert.Equal(expected, UnknownLifecycle.CanUnflag(status));

    [Theory]
    [InlineData(UnknownLifecycle.Dismissed, true)]
    [InlineData(UnknownLifecycle.New, false)]
    [InlineData(UnknownLifecycle.Flagged, false)]
    [InlineData(UnknownLifecycle.Enrolled, false)]
    public void CanReopen_FromDismissedOnly(string status, bool expected)
        => Assert.Equal(expected, UnknownLifecycle.CanReopen(status));

    [Theory]
    [InlineData(UnknownLifecycle.New, true)]
    [InlineData(UnknownLifecycle.Flagged, true)]
    [InlineData(UnknownLifecycle.Dismissed, true)]
    [InlineData(UnknownLifecycle.Enrolled, false)]
    public void CanMarkEnrolled_FromAnythingExceptEnrolled(string status, bool expected)
        => Assert.Equal(expected, UnknownLifecycle.CanMarkEnrolled(status));

    [Fact]
    public void StatusConstants_MatchStoredStrings()
    {
        Assert.Equal("New", UnknownLifecycle.New);
        Assert.Equal("Dismissed", UnknownLifecycle.Dismissed);
        Assert.Equal("Flagged", UnknownLifecycle.Flagged);
        Assert.Equal("Enrolled", UnknownLifecycle.Enrolled);
    }
}
