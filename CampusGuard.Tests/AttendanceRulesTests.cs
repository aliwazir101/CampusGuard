using CampusGuard.Core.Application.Attendance;
using CampusGuard.Core.Domain.Entities;

namespace CampusGuard.Tests;

/// <summary>
/// AttendanceRules is the single source of truth for what counts as
/// presence. These tests pin the taxonomy filter (formal grants only -
/// camera observations, rejects and reviews never count), the
/// direction-aware FirstIn/LastOut pair, the zero-hours rule for
/// open days, and the late cutoff boundary.
/// </summary>
public class AttendanceRulesTests
{
    private static AccessLog Log(
        string classification = "Access",
        string decision = "Grant",
        string direction = "Entry",
        int? personId = 1,
        bool isMatch = true,
        int hour = 9)
        => new()
        {
            EventClassification = classification,
            Decision = decision,
            Direction = direction,
            PersonId = personId,
            IsMatch = isMatch,
            TimestampUtc = new DateTime(2026, 7, 18, hour, 0, 0, DateTimeKind.Utc)
        };

    [Theory]
    [InlineData("Access", "Grant", true)]
    [InlineData("access", "grant", true)]   // case-insensitive
    [InlineData("Observation", "Grant", false)]
    [InlineData("Access", "Reject", false)]
    [InlineData("Access", "Review", false)]
    public void IsFormalPresenceEvent_RequiresAccessAndGrant(
        string classification, string decision, bool expected)
    {
        Assert.Equal(expected,
            AttendanceRules.IsFormalPresenceEvent(Log(classification, decision)));
    }

    [Fact]
    public void IsFormalPresenceEvent_RequiresPersonId()
    {
        Assert.False(AttendanceRules.IsFormalPresenceEvent(Log(personId: null)));
    }

    [Theory]
    [InlineData("Observation", true, true)]
    [InlineData("Observation", false, false)]  // no face match -> not a sighting
    [InlineData("Access", true, false)]        // formal events are not sightings
    public void IsCameraSighting_ObservationMatchesOnly(
        string classification, bool isMatch, bool expected)
    {
        Assert.Equal(expected,
            AttendanceRules.IsCameraSighting(Log(classification, isMatch: isMatch)));
    }

    [Fact]
    public void FirstInLastOut_AreDirectionAware()
    {
        var day = new[]
        {
            Log(direction: "Entry", hour: 8),
            Log(direction: "Exit", hour: 12),
            Log(direction: "Entry", hour: 13),
            Log(direction: "Exit", hour: 17)
        };

        Assert.Equal(8, AttendanceRules.FirstInUtc(day)!.Value.Hour);
        Assert.Equal(17, AttendanceRules.LastOutUtc(day)!.Value.Hour);
    }

    [Fact]
    public void EntryOnlyDay_HasNullLastOut()
    {
        var day = new[] { Log(direction: "Entry", hour: 8) };

        Assert.NotNull(AttendanceRules.FirstInUtc(day));
        Assert.Null(AttendanceRules.LastOutUtc(day));
    }

    [Fact]
    public void ExitOnlyDay_HasNullFirstIn()
    {
        var day = new[] { Log(direction: "Exit", hour: 17) };

        Assert.Null(AttendanceRules.FirstInUtc(day));
        Assert.NotNull(AttendanceRules.LastOutUtc(day));
    }

    [Fact]
    public void EmptySet_HasNoFirstInOrLastOut()
    {
        var none = Array.Empty<AccessLog>();

        Assert.Null(AttendanceRules.FirstInUtc(none));
        Assert.Null(AttendanceRules.LastOutUtc(none));
    }

    [Fact]
    public void PresenceHours_RequiresBothEndsInOrder()
    {
        var in8 = new DateTime(2026, 7, 18, 8, 0, 0);
        var out17 = new DateTime(2026, 7, 18, 17, 0, 0);

        Assert.Equal(9, AttendanceRules.PresenceHours(in8, out17), 3);
        Assert.Equal(0, AttendanceRules.PresenceHours(in8, null));
        Assert.Equal(0, AttendanceRules.PresenceHours(null, out17));
        Assert.Equal(0, AttendanceRules.PresenceHours(out17, in8)); // exit before entry
    }

    [Fact]
    public void IsLate_BoundaryIsExclusiveAt0915()
    {
        Assert.False(AttendanceRules.IsLate(new DateTime(2026, 7, 18, 9, 15, 0)));
        Assert.True(AttendanceRules.IsLate(new DateTime(2026, 7, 18, 9, 16, 0)));
        Assert.False(AttendanceRules.IsLate(null));
    }
    [Theory]
    [InlineData("Visitor", false)]
    [InlineData("visitor", false)]
    [InlineData("Student", true)]
    public void IsAttendancePersonType_ExcludesVisitorLifecycleRecords(
        string personType, bool expected)
    {
        Assert.Equal(expected, AttendanceRules.IsAttendancePersonType(personType));
    }

    [Theory]
    [InlineData(2026, 7, 24, true)]  // Friday
    [InlineData(2026, 7, 25, false)] // Saturday
    [InlineData(2026, 7, 26, false)] // Sunday
    public void IsScheduledAttendanceDay_UsesConservativeWeekdayCalendar(
        int year, int month, int day, bool expected)
    {
        Assert.Equal(
            expected,
            AttendanceRules.IsScheduledAttendanceDay(new DateTime(year, month, day)));
    }

}
