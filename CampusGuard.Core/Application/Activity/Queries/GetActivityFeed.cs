using CampusGuard.Core.Application.AccessLogs.Queries;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Users;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;

namespace CampusGuard.Core.Application.Activity.Queries;

/// <summary>
/// What the All activity page shows: the newest records of each panel, how
/// many records each panel has today, today's count per device kind (for the
/// device chips), and which kinds have a device or a record today (a chip
/// without either says "none connected yet", or "none in your area" when the
/// only device of that kind is outside the account's scope).
/// </summary>
public sealed record ActivityFeedDto(
    List<ActivityRecordDto> Observations,
    int ObservationsToday,
    List<ActivityRecordDto> Access,
    int AccessToday,
    IReadOnlyDictionary<ActivityDeviceKind, int> TodayByDevice,
    IReadOnlySet<ActivityDeviceKind> ConnectedDevices,
    // UI-3: kinds that only a camera OUTSIDE the account's control-room scope
    // has, so its chip says "none in your area" instead of "none connected
    // yet". Trailing and optional; null or empty for an unscoped account.
    IReadOnlySet<ActivityDeviceKind>? OutsideScopeDevices = null)
{
    public static ActivityFeedDto Empty { get; } = new(
        [], 0, [], 0,
        Enum.GetValues<ActivityDeviceKind>().ToDictionary(kind => kind, _ => 0),
        new HashSet<ActivityDeviceKind>());

    /// <summary>Today's records of every kind, both panels (the "All" chip).</summary>
    public int TodayTotal => TodayByDevice.Values.Sum();
}

/// <summary>
/// UI-2: both panels of the All activity page in one read.
/// <list type="bullet">
/// <item>Each count is 10, 20, 50 or 100; anything else becomes 10.</item>
/// <item>Newest first in each list.</item>
/// <item>Scope as the existing queries apply it: access logs by camera OR
/// person, plate events by camera; null = unscoped.</item>
/// <item>Simulated access logs are left out unless <paramref name="IncludeSimulated"/>
/// is true (plate events have no simulated flag).</item>
/// <item><paramref name="Device"/> narrows both lists and both today counts
/// to one device kind; <see cref="ActivityFeedDto.TodayByDevice"/> is never
/// narrowed.</item>
/// </list>
/// </summary>
public record GetActivityFeedQuery(
    int ObservationCount,
    int AccessCount,
    UserScope? Scope,
    bool IncludeSimulated = false,
    ActivityDeviceKind? Device = null) : IRequest<ActivityFeedDto>
{
    /// <summary>The Top N choices of a panel.</summary>
    public static IReadOnlyList<int> AllowedCounts { get; } = [10, 20, 50, 100];

    public const int DefaultCount = 10;

    public static int ClampCount(int count) => AllowedCounts.Contains(count) ? count : DefaultCount;
}

public class GetActivityFeedQueryHandler : IRequestHandler<GetActivityFeedQuery, ActivityFeedDto>
{
    /// <summary>
    /// Rows read from the "most recent" window of each table. A panel's
    /// candidates are this window PLUS today's rows, so a panel whose rows
    /// are sparse in the window (a sub control room, or Access records among
    /// many observations) is not empty while it has records today.
    /// </summary>
    public const int RecentWindow = 1000;

    private readonly IFaceDatabase _database;

    public GetActivityFeedQueryHandler(IFaceDatabase database)
    {
        _database = database;
    }

    public Task<ActivityFeedDto> Handle(GetActivityFeedQuery request, CancellationToken cancellationToken)
    {
        int observationCount = GetActivityFeedQuery.ClampCount(request.ObservationCount);
        int accessCount = GetActivityFeedQuery.ClampCount(request.AccessCount);
        var scope = request.Scope is { IsUnscoped: false } ? request.Scope : null;
        var device = request.Device;

        var cameras = _database.GetCameras().ToList();
        var kindBySource = new Dictionary<string, ActivityDeviceKind>(StringComparer.Ordinal);

        ActivityDeviceKind KindOf(string? sourceId)
        {
            string key = sourceId ?? "";
            if (!kindBySource.TryGetValue(key, out var kind))
                kindBySource[key] = kind = ActivityDevices.Kind(key, cameras);
            return kind;
        }

        bool InScope(AccessLog log) => scope == null || scope.AllowsAccessEvent(log.CameraId ?? "", log.PersonId);
        bool PlateInScope(PlateEvent plate) => scope == null || scope.AllowsPlateEvent(plate.CameraId ?? "");
        bool IsAccess(AccessLog log) => ActivityRecordMapper.PanelOf(log.EventClassification) == ActivityPanelKind.Access;
        bool OnDevice(AccessLog log) => device == null || KindOf(log.CameraId) == device;
        bool platesOnDevice = device is null or ActivityDeviceKind.Anpr;

        // ---- today (the local day), in scope -------------------------------
        var localStart = DateTime.SpecifyKind(DateTime.Today, DateTimeKind.Local);
        var fromUtc = localStart.ToUniversalTime();
        var toUtc = localStart.AddDays(1).ToUniversalTime();

        var todayLogs = _database
            .GetAccessLogsInRange(fromUtc, toUtc, includeSimulated: request.IncludeSimulated)
            .Where(InScope)
            .ToList();
        var todayPlates = _database.GetPlateEventsInRange(fromUtc, toUtc).Where(PlateInScope).ToList();

        var todayByDevice = Enum.GetValues<ActivityDeviceKind>().ToDictionary(kind => kind, _ => 0);
        int observationsToday = 0;
        int accessToday = 0;

        foreach (var log in todayLogs)
        {
            todayByDevice[KindOf(log.CameraId)]++;
            if (!OnDevice(log)) continue;
            if (IsAccess(log)) accessToday++;
            else observationsToday++;
        }

        todayByDevice[ActivityDeviceKind.Anpr] += todayPlates.Count;
        if (platesOnDevice) observationsToday += todayPlates.Count;

        // ---- candidates: the recent window plus today ----------------------
        var logsById = new Dictionary<int, AccessLog>();
        foreach (var log in _database.GetRecentAccessLogs(RecentWindow, includeSimulated: request.IncludeSimulated))
            if (InScope(log)) logsById[log.Id] = log;
        foreach (var log in todayLogs)
            logsById[log.Id] = log;

        var observationLogs = Newest(logsById.Values.Where(log => !IsAccess(log) && OnDevice(log)), observationCount);
        var accessLogs = Newest(logsById.Values.Where(log => IsAccess(log) && OnDevice(log)), accessCount);

        var plates = new List<PlateEvent>();
        if (platesOnDevice)
        {
            var platesById = new Dictionary<int, PlateEvent>();
            foreach (var plate in _database.GetRecentPlateEvents(RecentWindow))
                if (PlateInScope(plate)) platesById[plate.Id] = plate;
            foreach (var plate in todayPlates)
                platesById[plate.Id] = plate;

            plates = platesById.Values
                .OrderByDescending(plate => plate.TimestampUtc)
                .ThenByDescending(plate => plate.Id)
                .Take(observationCount)
                .ToList();
        }

        // ---- map only what is shown ----------------------------------------
        var authority = new AccessAuthorityProjection(_database);
        authority.Load(observationLogs);

        var persons = new Dictionary<int, Person?>();

        Person? PersonOf(AccessLog log)
        {
            if (log.PersonId is not int id) return null;
            if (!persons.TryGetValue(id, out var person))
                persons[id] = person = _database.GetPersonById(id);
            return person;
        }

        ActivityRecordDto Map(AccessLog log) =>
            ActivityRecordMapper.From(log, PersonOf(log), authority.IsRevoked(log), cameras);

        var observations = observationLogs.Select(Map)
            .Concat(plates.Select(plate => ActivityRecordMapper.From(plate, cameras)))
            .OrderByDescending(record => record.TimestampLocal)
            .ThenByDescending(record => record.RowId)
            .ThenBy(record => record.Key, StringComparer.Ordinal)
            .Take(observationCount)
            .ToList();

        var access = accessLogs.Select(Map).ToList();

        // ---- which kinds exist for this account ----------------------------
        var connected = new HashSet<ActivityDeviceKind>();
        var outsideScope = new HashSet<ActivityDeviceKind>();
        foreach (var camera in cameras)
        {
            if (!camera.Enabled) continue;
            var kinds = ActivityDevices.KindsOf(camera, cameras);
            if (scope != null && !scope.AllowsCamera(camera.Name))
                outsideScope.UnionWith(kinds);
            else
                connected.UnionWith(kinds);
        }

        foreach (var (kind, count) in todayByDevice)
            if (count > 0) connected.Add(kind);

        // A kind the account can use is never "outside its area".
        outsideScope.ExceptWith(connected);

        return Task.FromResult(new ActivityFeedDto(
            observations, observationsToday, access, accessToday, todayByDevice, connected, outsideScope));
    }

    private static List<AccessLog> Newest(IEnumerable<AccessLog> logs, int count) => logs
        .OrderByDescending(log => log.TimestampUtc)
        .ThenByDescending(log => log.Id)
        .Take(count)
        .ToList();
}
