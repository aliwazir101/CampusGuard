using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Users;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Persistence;

namespace CampusGuard.Core.Application.AccessEvents.Queries;

/// <summary>
/// The Entry/Exit page's four KPIs plus access-point status - computed
/// STRICTLY from the formal ACCESS stream (spec non-negotiable #5:
/// "Currently Inside must be based on valid access events, not camera
/// sightings"). Camera observations do not move any of these numbers.
/// </summary>
public record AccessPointStatusDto(string Name, string State); // Online | Stale | Offline

public record EntryExitStatsDto(
    int EntriesToday,
    int ExitsToday,
    int CurrentlyInside,        // persons; verified/correlated Grants only
    bool InsideIsAvailable,     // false when no verified person-access source exists yet
    int DeniedToday,
    List<AccessPointStatusDto> AccessPoints
);

public record GetEntryExitStatsQuery(UserScope? Scope = null) : IRequest<EntryExitStatsDto>;

public class GetEntryExitStatsQueryHandler : IRequestHandler<GetEntryExitStatsQuery, EntryExitStatsDto>
{
    private readonly IFaceDatabase _database;

    public GetEntryExitStatsQueryHandler(IFaceDatabase database)
    {
        _database = database;
    }

    public Task<EntryExitStatsDto> Handle(GetEntryExitStatsQuery request, CancellationToken cancellationToken)
    {
        bool scoped = request.Scope is { IsUnscoped: false };
        var dayStartUtc = DateTime.SpecifyKind(DateTime.Today, DateTimeKind.Local).ToUniversalTime();
        var nowUtc = DateTime.UtcNow;

        // ---- ACCESS stream only --------------------------------------------
        // A true 7-day RANGE query replaces the old recent-1000 buffer:
        // on a busy site the buffer could silently drop part of today,
        // corrupting every number below. The bounded window also defines
        // "currently inside" honestly - anyone whose last granted entry
        // is older than 7 days with no exit ages out of the count.
        var windowFromUtc = nowUtc.AddDays(-7);
        var accessLogs = _database.GetAccessLogsInRange(windowFromUtc, nowUtc.AddMinutes(1))
            .Where(l => string.Equals(
                l.EventClassification, EventClassification.Access, StringComparison.OrdinalIgnoreCase))
            .Where(l => !scoped || request.Scope!.AllowsAccessEvent(l.CameraId, l.PersonId))
            .ToList();

        List<Domain.Entities.PlateEvent> plates;
        try
        {
            plates = _database.GetPlateEventsInRange(dayStartUtc, nowUtc)
                .Where(p => !scoped || request.Scope!.AllowsPlateEvent(p.CameraId))
                .ToList();
        }
        catch { plates = new List<Domain.Entities.PlateEvent>(); }

        bool IsEntry(string d) => string.Equals(d, "Entry", StringComparison.OrdinalIgnoreCase);
        bool IsExit(string d) => string.Equals(d, "Exit", StringComparison.OrdinalIgnoreCase);
        bool IsGrant(string d) => string.Equals(d, "Grant", StringComparison.OrdinalIgnoreCase);
        bool IsReject(string d) => string.Equals(d, "Reject", StringComparison.OrdinalIgnoreCase);

        var todayLogs = accessLogs.Where(l => l.TimestampUtc >= dayStartUtc).ToList();

        int entriesToday =
            todayLogs.Count(l => IsGrant(l.Decision) && IsEntry(l.Direction)) +
            plates.Count(p => IsGrant(p.Decision) && IsEntry(p.Direction));

        int exitsToday =
            todayLogs.Count(l => IsGrant(l.Decision) && IsExit(l.Direction)) +
            plates.Count(p => IsGrant(p.Decision) && IsExit(p.Direction));

        int deniedToday =
            todayLogs.Count(l => IsReject(l.Decision)) +
            plates.Count(p => IsReject(p.Decision));

        // ---- Currently Inside (persons) ------------------------------------
        // Last verified/correlated GRANTED person transaction decides state:
        // Entry => Inside, Exit => Outside. Computed over the 7-day formal
        // window (not the calendar day - someone who entered yesterday and
        // never exited is still inside). Vehicles are not "inside persons"
        // and are deliberately excluded.
        bool Trustworthy(string level) =>
            string.Equals(level, VerificationLevel.Verified, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(level, VerificationLevel.Correlated, StringComparison.OrdinalIgnoreCase);

        var personMoves = accessLogs
            .Where(l => l.PersonId.HasValue && IsGrant(l.Decision) && Trustworthy(l.VerificationLevel))
            .ToList();

        int currentlyInside = personMoves
            .GroupBy(l => l.PersonId!.Value)
            .Count(g => IsEntry(g.OrderByDescending(l => l.TimestampUtc).First().Direction));

        // Honesty flag: with zero trustworthy person-access transactions in
        // the buffer the number is structurally 0, not "campus is empty" -
        // the UI shows "No verified source yet" instead of a confident 0.
        bool insideAvailable = personMoves.Count > 0;

        // ---- Access-point status --------------------------------------------
        // Access points = devices that can SOURCE formal transactions:
        // FaceAccess / AiEntryExit / ANPR-role cameras (plus real readers
        // when hardware arrives). Health comes from the existing
        // DeviceHealth heartbeats with the dashboard's freshness rule.
        var accessRoleNames = _database.GetCameras()
            .Where(c =>
                string.Equals(c.OperationalPurpose, CameraOperationalPurpose.FaceAccess, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(c.OperationalPurpose, CameraOperationalPurpose.AiEntryExit, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(c.OperationalPurpose, CameraOperationalPurpose.Anpr, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(c.Purpose, "Plate", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(c.Purpose, "Both", StringComparison.OrdinalIgnoreCase))
            .Select(c => c.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var points = _database.GetDeviceHealths()
            .Where(d => string.Equals(d.DeviceType, "Camera", StringComparison.OrdinalIgnoreCase))
            .Where(d => accessRoleNames.Contains(d.DeviceId))
            .Where(d => !scoped || request.Scope!.AllowsCamera(d.DeviceId))
            .Select(d =>
            {
                string state = !d.IsOnline ? "Offline"
                    : (nowUtc - d.LastSeenUtc).TotalSeconds > 90 ? "Stale"
                    : "Online";
                return new AccessPointStatusDto(DisplayName(d.DeviceId), state);
            })
            .OrderBy(p => p.Name)
            .ToList();

        return Task.FromResult(new EntryExitStatsDto(
            entriesToday, exitsToday, currentlyInside, insideAvailable, deniedToday, points));
    }

    private static string DisplayName(string deviceId)
    {
        int metaStart = deviceId.IndexOf(" [", StringComparison.Ordinal);
        var value = metaStart > 0 ? deviceId[..metaStart].Trim() : deviceId.Trim();
        return string.IsNullOrWhiteSpace(value) ? "Access Point" : value;
    }
}
