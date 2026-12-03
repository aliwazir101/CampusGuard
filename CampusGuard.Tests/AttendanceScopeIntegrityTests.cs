using CampusGuard.Core.Application.Attendance.Queries;
using CampusGuard.Infrastructure.Persistence;

namespace CampusGuard.Tests;

/// <summary>
/// U18.1 pins the attendance-population boundary and conservative default
/// calendar at the query layer. Visitor lifecycle records must never become
/// attendance rows, and weekend missing-access rows must never become absent.
/// </summary>
public class AttendanceScopeIntegrityTests
{
    [Fact]
    public async Task DailyProjection_ExcludesVisitors_AndMarksSaturdayNotScheduled()
    {
        var database = new MockFaceDatabase();
        var handler = new GetAttendanceProjectionQueryHandler(database);

        List<AttendanceRowDto> rows = await handler.Handle(
            new GetAttendanceProjectionQuery(new DateTime(2026, 7, 25)),
            CancellationToken.None);

        Assert.Equal(2, rows.Count);
        Assert.DoesNotContain(
            rows,
            row => string.Equals(row.PersonType, "Visitor", StringComparison.OrdinalIgnoreCase));
        Assert.All(rows, row => Assert.False(row.Scheduled));
    }

    [Fact]
    public async Task RangeProjection_UsesWeekdaysOnlyForScheduledAbsenceDenominator()
    {
        var database = new MockFaceDatabase();
        var handler = new GetAttendanceRangeQueryHandler(database);

        List<AttendanceRangeRowDto> rows = await handler.Handle(
            new GetAttendanceRangeQuery(
                new DateTime(2026, 7, 24),
                new DateTime(2026, 7, 26)),
            CancellationToken.None);

        Assert.Equal(2, rows.Count);
        Assert.All(rows, row =>
        {
            Assert.Collection(
                row.Days,
                friday => Assert.True(friday.Scheduled),
                saturday => Assert.False(saturday.Scheduled),
                sunday => Assert.False(sunday.Scheduled));
        });
    }
}
