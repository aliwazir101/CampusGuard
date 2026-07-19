using CampusGuard.Core.Domain.Entities;

namespace CampusGuard.Core.Application.Attendance;

/// <summary>
/// The single source of truth for what counts as ATTENDANCE.
///
/// Presence = a GRANTED formal ACCESS transaction tied to a person
/// (card scan / access terminal: EventClassification "Access",
/// Decision "Grant"). Camera face sightings are Observations - they
/// never unlock doors (P0) and they never count as presence (P2b).
/// Legacy rows default to Observation, so pre-taxonomy history cannot
/// inflate attendance either.
///
/// FirstIn / LastOut are DIRECTION-aware: FirstIn is the earliest
/// granted ENTRY, LastOut the latest granted EXIT. Someone who badged
/// in but never out has a null LastOut ("no exit recorded") and
/// contributes zero presence-hours for that day - hours are only
/// claimed when both ends of the visit were actually recorded.
/// </summary>
public static class AttendanceRules
{
    /// <summary>Shift late-arrival cutoff (09:15 local) - shared by the
    /// daily badge, the range matrix, analytics and the CSV export.</summary>
    public static readonly TimeSpan LateCutoff = new(9, 15, 0);

    public static bool IsFormalPresenceEvent(AccessLog log)
        => log.PersonId.HasValue
           && Eq(log.EventClassification, "Access")
           && Eq(log.Decision, "Grant");

    public static bool IsCameraSighting(AccessLog log)
        => log.PersonId.HasValue
           && log.IsMatch
           && Eq(log.EventClassification, "Observation");

    public static bool IsEntry(string direction) => Eq(direction, "Entry");
    public static bool IsExit(string direction) => Eq(direction, "Exit");

    /// <summary>Earliest granted ENTRY in the set (UTC); null when the
    /// person never badged in.</summary>
    public static DateTime? FirstInUtc(IEnumerable<AccessLog> formalGrants)
        => formalGrants.Where(l => IsEntry(l.Direction))
                       .Select(l => (DateTime?)l.TimestampUtc)
                       .Min();

    /// <summary>Latest granted EXIT in the set (UTC); null when no exit
    /// was recorded.</summary>
    public static DateTime? LastOutUtc(IEnumerable<AccessLog> formalGrants)
        => formalGrants.Where(l => IsExit(l.Direction))
                       .Select(l => (DateTime?)l.TimestampUtc)
                       .Max();

    /// <summary>Presence hours for one day - zero unless both an entry
    /// and a LATER exit exist. Works on either UTC or local pairs.</summary>
    public static double PresenceHours(DateTime? firstIn, DateTime? lastOut)
        => firstIn.HasValue && lastOut.HasValue && lastOut.Value > firstIn.Value
            ? (lastOut.Value - firstIn.Value).TotalHours
            : 0;

    public static bool IsLate(DateTime? firstInLocal)
        => firstInLocal.HasValue && firstInLocal.Value.TimeOfDay > LateCutoff;

    private static bool Eq(string a, string b)
        => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
