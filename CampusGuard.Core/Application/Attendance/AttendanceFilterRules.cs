using CampusGuard.Core.Application.Attendance.Queries;

namespace CampusGuard.Core.Application.Attendance;

/// <summary>
/// U18.2 keeps Attendance filtering deterministic and shared between the
/// interactive workspace and the Admin CSV export. These helpers only filter
/// already-authoritative attendance projections; they never redefine what
/// creates presence.
/// </summary>
public sealed record AttendanceDailyFilter(
    string Search = "",
    string AttendanceState = "All",
    string Role = "All",
    string Schedule = "All",
    string Arrival = "All",
    string RecordState = "All",
    string Evidence = "All");

public sealed record AttendanceRangeFilter(
    string Search = "",
    string Role = "All",
    string Rate = "All",
    string Presence = "All",
    string Punctuality = "All",
    string RecordState = "All");

public static class AttendanceFilterRules
{
    public static List<AttendanceRowDto> ApplyDaily(
        IEnumerable<AttendanceRowDto> source,
        AttendanceDailyFilter filter)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(filter);

        return source
            .Where(row => MatchesDailySearch(row, filter.Search))
            .Where(row => MatchesRole(row.PersonType, filter.Role))
            .Where(row => MatchesDailyAttendanceState(row, filter.AttendanceState))
            .Where(row => MatchesDailySchedule(row, filter.Schedule))
            .Where(row => MatchesDailyArrival(row, filter.Arrival))
            .Where(row => MatchesDailyRecordState(row, filter.RecordState))
            .Where(row => MatchesDailyEvidence(row, filter.Evidence))
            .ToList();
    }

    public static List<AttendanceRangeRowDto> ApplyRange(
        IEnumerable<AttendanceRangeRowDto> source,
        AttendanceRangeFilter filter)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(filter);

        return source
            .Where(row => MatchesRangeSearch(row, filter.Search))
            .Where(row => MatchesRole(row.PersonType, filter.Role))
            .Where(row => MatchesRangeRate(row, filter.Rate))
            .Where(row => MatchesRangePresence(row, filter.Presence))
            .Where(row => MatchesRangePunctuality(row, filter.Punctuality))
            .Where(row => MatchesRangeRecordState(row, filter.RecordState))
            .ToList();
    }

    public static int ScheduledDays(AttendanceRangeRowDto row) =>
        row.Days.Count(day => day.Scheduled);

    public static int ScheduledPresentDays(AttendanceRangeRowDto row) =>
        row.Days.Count(day => day.Scheduled && day.Present);

    public static double AttendanceRate(AttendanceRangeRowDto row)
    {
        int scheduled = ScheduledDays(row);
        return scheduled == 0
            ? 0
            : ScheduledPresentDays(row) * 100.0 / scheduled;
    }

    public static bool HasOpenRecord(AttendanceRangeRowDto row) =>
        row.Days.Any(day => day.Present && day.FirstIn.HasValue && !day.LastOut.HasValue);

    public static bool HasIncompleteRecord(AttendanceRangeRowDto row) =>
        row.Days.Any(day => day.Present && (!day.FirstIn.HasValue || !day.LastOut.HasValue));

    private static bool MatchesDailySearch(AttendanceRowDto row, string? search)
    {
        string token = Normalize(search);
        return token.Length == 0
            || Contains(row.Name, token)
            || Contains(row.RegistrationNo, token)
            || Contains(row.PersonType, token);
    }

    private static bool MatchesRangeSearch(AttendanceRangeRowDto row, string? search)
    {
        string token = Normalize(search);
        return token.Length == 0
            || Contains(row.Name, token)
            || Contains(row.RegistrationNo, token)
            || Contains(row.PersonType, token);
    }

    private static bool MatchesRole(string? actual, string? requested) =>
        IsAll(requested)
        || string.Equals(
            NormalizeLabel(actual),
            NormalizeLabel(requested),
            StringComparison.OrdinalIgnoreCase);

    private static bool MatchesDailyAttendanceState(AttendanceRowDto row, string? value) =>
        NormalizeKey(value) switch
        {
            "present" => row.Present,
            "absent" => row.Scheduled && !row.Present,
            "observation" => !row.Present && row.ObservationsCount > 0,
            "notscheduled" => !row.Scheduled && !row.Present,
            _ => true
        };

    private static bool MatchesDailySchedule(AttendanceRowDto row, string? value) =>
        NormalizeKey(value) switch
        {
            "scheduled" => row.Scheduled,
            "notscheduled" => !row.Scheduled,
            _ => true
        };

    private static bool MatchesDailyArrival(AttendanceRowDto row, string? value) =>
        NormalizeKey(value) switch
        {
            "ontime" => row.Present && row.Scheduled && row.FirstIn.HasValue && !AttendanceRules.IsLate(row.FirstIn),
            "late" => row.Present && row.Scheduled && AttendanceRules.IsLate(row.FirstIn),
            "noentry" => !row.Present,
            _ => true
        };

    private static bool MatchesDailyRecordState(AttendanceRowDto row, string? value) =>
        NormalizeKey(value) switch
        {
            "complete" => row.Present && row.FirstIn.HasValue && row.LastOut.HasValue,
            "open" => row.Present && row.FirstIn.HasValue && !row.LastOut.HasValue,
            "incomplete" => row.Present && (!row.FirstIn.HasValue || !row.LastOut.HasValue),
            "noformal" => !row.Present,
            _ => true
        };

    private static bool MatchesDailyEvidence(AttendanceRowDto row, string? value) =>
        NormalizeKey(value) switch
        {
            "formal" => row.EventsCount > 0,
            "camera" => row.ObservationsCount > 0,
            "both" => row.EventsCount > 0 && row.ObservationsCount > 0,
            "none" => row.EventsCount == 0 && row.ObservationsCount == 0,
            _ => true
        };

    private static bool MatchesRangeRate(AttendanceRangeRowDto row, string? value)
    {
        int scheduled = ScheduledDays(row);
        double rate = AttendanceRate(row);

        return NormalizeKey(value) switch
        {
            "excellent" => scheduled > 0 && rate >= 90,
            "good" => scheduled > 0 && rate >= 75 && rate < 90,
            "watch" => scheduled > 0 && rate >= 50 && rate < 75,
            "critical" => scheduled > 0 && rate < 50,
            "noschedule" => scheduled == 0,
            _ => true
        };
    }

    private static bool MatchesRangePresence(AttendanceRangeRowDto row, string? value)
    {
        int scheduled = ScheduledDays(row);
        int present = ScheduledPresentDays(row);

        return NormalizeKey(value) switch
        {
            "perfect" => scheduled > 0 && present == scheduled,
            "haspresence" => row.Days.Any(day => day.Present),
            "hasabsence" => scheduled > 0 && present < scheduled,
            "nopresence" => !row.Days.Any(day => day.Present),
            _ => true
        };
    }

    private static bool MatchesRangePunctuality(AttendanceRangeRowDto row, string? value) =>
        NormalizeKey(value) switch
        {
            "ontimeonly" => row.Days.Any(day => day.Scheduled && day.Present)
                && row.Days.Where(day => day.Scheduled && day.Present)
                    .All(day => day.FirstIn.HasValue && !day.Late),
            "haslate" => row.LateDays > 0,
            "nopresence" => ScheduledPresentDays(row) == 0,
            _ => true
        };

    private static bool MatchesRangeRecordState(AttendanceRangeRowDto row, string? value) =>
        NormalizeKey(value) switch
        {
            "complete" => row.Days.Any(day => day.Present)
                && row.Days.Where(day => day.Present)
                    .All(day => day.FirstIn.HasValue && day.LastOut.HasValue),
            "hasopen" => HasOpenRecord(row),
            "hasincomplete" => HasIncompleteRecord(row),
            "nohours" => row.TotalHours <= 0,
            _ => true
        };

    private static bool IsAll(string? value) =>
        string.IsNullOrWhiteSpace(value)
        || string.Equals(value, "All", StringComparison.OrdinalIgnoreCase);

    private static string Normalize(string? value) =>
        value?.Trim() ?? string.Empty;

    private static string NormalizeLabel(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "Unassigned" : value.Trim();

    private static string NormalizeKey(string? value) =>
        Normalize(value).Replace(" ", string.Empty).Replace("-", string.Empty).ToLowerInvariant();

    private static bool Contains(string? value, string token) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Contains(token, StringComparison.OrdinalIgnoreCase);
}
