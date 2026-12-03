using CampusGuard.Core.Application.Attendance;
using CampusGuard.Core.Application.Attendance.Queries;

namespace CampusGuard.Tests;

/// <summary>
/// U18.2 pins the filter contract shared by the Attendance workspace and
/// filtered Admin CSV export. Filtering must never redefine formal presence.
/// </summary>
public class AttendanceFilterRulesTests
{
    private static AttendanceRowDto Daily(
        string name,
        string registration,
        string role,
        bool present,
        bool scheduled = true,
        int firstHour = 8,
        bool hasFirst = true,
        bool hasLast = true,
        int formalEvents = 0,
        int observations = 0)
    {
        DateTime? first = present && hasFirst
            ? new DateTime(2026, 7, 24, firstHour, 30, 0)
            : null;
        DateTime? last = present && hasLast
            ? new DateTime(2026, 7, 24, 17, 0, 0)
            : null;

        return new AttendanceRowDto(
            name,
            registration,
            role,
            present,
            scheduled,
            first,
            last,
            formalEvents,
            observations);
    }

    private static AttendanceDayCell Day(
        int day,
        bool present,
        bool scheduled = true,
        bool late = false,
        bool hasFirst = true,
        bool hasLast = true)
    {
        DateTime date = new(2026, 7, day);
        return new AttendanceDayCell(
            date,
            present,
            scheduled,
            present && hasFirst ? date.AddHours(late ? 10 : 8) : null,
            present && hasLast ? date.AddHours(17) : null,
            present ? 2 : 0,
            late);
    }

    private static AttendanceRangeRowDto Range(
        int id,
        string name,
        string registration,
        string role,
        params AttendanceDayCell[] days)
    {
        int daysPresent = days.Count(day => day.Present);
        int lateDays = days.Count(day => day.Scheduled && day.Late);
        double totalHours = days.Sum(day =>
            day.Present && day.FirstIn.HasValue && day.LastOut.HasValue
                ? (day.LastOut.Value - day.FirstIn.Value).TotalHours
                : 0);

        return new AttendanceRangeRowDto(
            id,
            name,
            registration,
            role,
            days.ToList(),
            daysPresent,
            lateDays,
            totalHours,
            daysPresent == 0 ? 0 : totalHours / daysPresent);
    }

    [Fact]
    public void DailyFilter_SearchMatchesNameRegistrationAndRole()
    {
        var rows = new[]
        {
            Daily("Muhammad Ali", "STD-100", "Student", false),
            Daily("Noor Saeed", "FAC-200", "Faculty", false)
        };

        Assert.Single(AttendanceFilterRules.ApplyDaily(rows, new(Search: "ali")));
        Assert.Single(AttendanceFilterRules.ApplyDaily(rows, new(Search: "FAC-200")));
        Assert.Single(AttendanceFilterRules.ApplyDaily(rows, new(Search: "student")));
    }

    [Fact]
    public void DailyFilter_AttendanceStateAndScheduleCanBeCombined()
    {
        var rows = new[]
        {
            Daily("Present", "1", "Student", true, scheduled: true, formalEvents: 2),
            Daily("Absent", "2", "Student", false, scheduled: true),
            Daily("Observation", "3", "Faculty", false, scheduled: true, observations: 2),
            Daily("Weekend", "4", "Faculty", false, scheduled: false)
        };

        Assert.Equal(
            "Observation",
            AttendanceFilterRules.ApplyDaily(rows, new(AttendanceState: "Observation")).Single().Name);

        List<AttendanceRowDto> filtered = AttendanceFilterRules.ApplyDaily(
            rows,
            new(AttendanceState: "NotScheduled", Schedule: "NotScheduled"));

        Assert.Single(filtered);
        Assert.Equal("Weekend", filtered[0].Name);
    }

    [Fact]
    public void DailyFilter_ArrivalSeparatesOnTimeLateAndNoEntry()
    {
        var rows = new[]
        {
            Daily("On time", "1", "Student", true, firstHour: 8, formalEvents: 2),
            Daily("Late", "2", "Student", true, firstHour: 10, formalEvents: 2),
            Daily("Absent", "3", "Student", false)
        };

        Assert.Equal("On time", AttendanceFilterRules.ApplyDaily(rows, new(Arrival: "OnTime")).Single().Name);
        Assert.Equal("Late", AttendanceFilterRules.ApplyDaily(rows, new(Arrival: "Late")).Single().Name);
        Assert.Equal("Absent", AttendanceFilterRules.ApplyDaily(rows, new(Arrival: "NoEntry")).Single().Name);
    }

    [Fact]
    public void DailyFilter_RecordStateFindsCompleteOpenIncompleteAndNoFormal()
    {
        var rows = new[]
        {
            Daily("Complete", "1", "Student", true, formalEvents: 2),
            Daily("Open", "2", "Student", true, hasLast: false, formalEvents: 1),
            Daily("Exit only", "3", "Faculty", true, hasFirst: false, formalEvents: 1),
            Daily("None", "4", "Faculty", false)
        };

        Assert.Equal("Complete", AttendanceFilterRules.ApplyDaily(rows, new(RecordState: "Complete")).Single().Name);
        Assert.Equal("Open", AttendanceFilterRules.ApplyDaily(rows, new(RecordState: "Open")).Single().Name);
        Assert.Equal(2, AttendanceFilterRules.ApplyDaily(rows, new(RecordState: "Incomplete")).Count);
        Assert.Equal("None", AttendanceFilterRules.ApplyDaily(rows, new(RecordState: "NoFormal")).Single().Name);
    }

    [Fact]
    public void DailyFilter_EvidenceSupportsFormalCameraBothAndNone()
    {
        var rows = new[]
        {
            Daily("Formal", "1", "Student", true, formalEvents: 2),
            Daily("Camera", "2", "Student", false, observations: 3),
            Daily("Both", "3", "Faculty", true, formalEvents: 2, observations: 1),
            Daily("None", "4", "Faculty", false)
        };

        Assert.Equal(2, AttendanceFilterRules.ApplyDaily(rows, new(Evidence: "Formal")).Count);
        Assert.Equal(2, AttendanceFilterRules.ApplyDaily(rows, new(Evidence: "Camera")).Count);
        Assert.Equal("Both", AttendanceFilterRules.ApplyDaily(rows, new(Evidence: "Both")).Single().Name);
        Assert.Equal("None", AttendanceFilterRules.ApplyDaily(rows, new(Evidence: "None")).Single().Name);
    }

    [Fact]
    public void RangeFilter_SearchAndRoleUseTheSamePopulation()
    {
        var rows = new[]
        {
            Range(1, "Muhammad Ali", "STD-1", "Student", Day(20, true)),
            Range(2, "Noor Saeed", "FAC-2", "Faculty", Day(20, true))
        };

        List<AttendanceRangeRowDto> filtered = AttendanceFilterRules.ApplyRange(
            rows,
            new(Search: "noor", Role: "Faculty"));

        Assert.Single(filtered);
        Assert.Equal(2, filtered[0].PersonId);
    }

    [Fact]
    public void RangeFilter_RateBucketsUseScheduledDaysOnly()
    {
        var rows = new[]
        {
            Range(1, "Excellent", "1", "Student", Day(20, true), Day(21, true)),
            Range(2, "Critical", "2", "Student", Day(20, false), Day(21, true)),
            Range(3, "No schedule", "3", "Faculty", Day(25, false, scheduled: false))
        };

        Assert.Equal("Excellent", AttendanceFilterRules.ApplyRange(rows, new(Rate: "Excellent")).Single().Name);
        Assert.Equal("Critical", AttendanceFilterRules.ApplyRange(rows, new(Rate: "Watch")).Single().Name);
        Assert.Equal("No schedule", AttendanceFilterRules.ApplyRange(rows, new(Rate: "NoSchedule")).Single().Name);
    }

    [Fact]
    public void RangeFilter_PresencePatternsSeparatePerfectAbsenceAndNoPresence()
    {
        var rows = new[]
        {
            Range(1, "Perfect", "1", "Student", Day(20, true), Day(21, true)),
            Range(2, "Mixed", "2", "Student", Day(20, true), Day(21, false)),
            Range(3, "None", "3", "Faculty", Day(20, false), Day(21, false))
        };

        Assert.Equal("Perfect", AttendanceFilterRules.ApplyRange(rows, new(Presence: "Perfect")).Single().Name);
        Assert.Equal(2, AttendanceFilterRules.ApplyRange(rows, new(Presence: "HasAbsence")).Count);
        Assert.Equal("None", AttendanceFilterRules.ApplyRange(rows, new(Presence: "NoPresence")).Single().Name);
    }

    [Fact]
    public void RangeFilter_PunctualitySeparatesNoLateLateAndNoPresence()
    {
        var rows = new[]
        {
            Range(1, "On time", "1", "Student", Day(20, true)),
            Range(2, "Late", "2", "Student", Day(20, true, late: true)),
            Range(3, "None", "3", "Faculty", Day(20, false))
        };

        Assert.Equal("On time", AttendanceFilterRules.ApplyRange(rows, new(Punctuality: "OnTimeOnly")).Single().Name);
        Assert.Equal("Late", AttendanceFilterRules.ApplyRange(rows, new(Punctuality: "HasLate")).Single().Name);
        Assert.Equal("None", AttendanceFilterRules.ApplyRange(rows, new(Punctuality: "NoPresence")).Single().Name);
    }

    [Fact]
    public void RangeFilter_RecordQualityFindsCompleteOpenIncompleteAndNoHours()
    {
        var rows = new[]
        {
            Range(1, "Complete", "1", "Student", Day(20, true)),
            Range(2, "Open", "2", "Student", Day(20, true, hasLast: false)),
            Range(3, "Exit only", "3", "Faculty", Day(20, true, hasFirst: false)),
            Range(4, "None", "4", "Faculty", Day(20, false))
        };

        Assert.Equal("Complete", AttendanceFilterRules.ApplyRange(rows, new(RecordState: "Complete")).Single().Name);
        Assert.Equal("Open", AttendanceFilterRules.ApplyRange(rows, new(RecordState: "HasOpen")).Single().Name);
        Assert.Equal(2, AttendanceFilterRules.ApplyRange(rows, new(RecordState: "HasIncomplete")).Count);
        Assert.Equal(3, AttendanceFilterRules.ApplyRange(rows, new(RecordState: "NoHours")).Count);
    }
}
