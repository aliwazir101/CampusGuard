using CampusGuard.Core.Application.Activity;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Evidence;
using CampusGuard.Core.Application.Users;
using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;

namespace CampusGuard.Core.Application.Dashboard;

/// <summary>
/// UI-4: today's numbers of the Live and Overview pages, in the account's scope.
/// </summary>
/// <param name="KnownPeople">Recognised people seen today, each person counted once.</param>
/// <param name="WatchlistMatches">Watchlist face matches plus watchlist plate reads today.</param>
/// <param name="PlateReads">Plate reads today (one vehicle can be read more than once).</param>
/// <param name="AccessRecords">Formal access records today (terminals, card readers). Zero until one is connected.</param>
/// <param name="Entries">Granted entries among the access records.</param>
/// <param name="Exits">Granted exits among the access records.</param>
public sealed record TodayNumbersDto(
    int KnownPeople,
    int WatchlistMatches,
    int PlateReads,
    int AccessRecords,
    int Entries,
    int Exits)
{
    public static TodayNumbersDto Empty { get; } = new(0, 0, 0, 0, 0, 0);
}

/// <summary>
/// What the database knows about one enabled camera today. The state of the
/// tile (online, not responding, offline) is decided by <see cref="CameraTiles"/>.
/// </summary>
/// <param name="Name">The stored name (scope, health rows and events use it).</param>
/// <param name="Health">The camera's newest health row; null when the Worker never reported it.</param>
/// <param name="SightingsToday">Access logs and plate reads from this camera today.</param>
/// <param name="NewestPicture">The newest record of today that still has a picture; null when none has.</param>
public sealed record CameraFactsDto(
    int Id,
    string Name,
    string DisplayName,
    string Purpose,
    DeviceHealth? Health,
    int SightingsToday,
    ActivityRecordDto? NewestPicture);

public sealed record LiveBoardDto(
    TodayNumbersDto Today,
    IReadOnlyList<CameraFactsDto> Cameras,
    int CamerasTurnedOff)
{
    public static LiveBoardDto Empty { get; } = new(TodayNumbersDto.Empty, [], 0);
}

/// <summary>
/// UI-4: today's numbers and the facts of each camera in one read of today's
/// access logs and plate reads (a range query, never the recent-N window).
/// Scope as the other queries apply it: access logs by camera OR person,
/// plate reads and cameras by camera; null = unscoped. Test records are
/// never counted.
/// </summary>
public record GetLiveBoardQuery(UserScope? Scope = null) : IRequest<LiveBoardDto>;

public class GetLiveBoardQueryHandler : IRequestHandler<GetLiveBoardQuery, LiveBoardDto>
{
    private readonly IFaceDatabase _database;

    public GetLiveBoardQueryHandler(IFaceDatabase database)
    {
        _database = database;
    }

    public Task<LiveBoardDto> Handle(GetLiveBoardQuery request, CancellationToken cancellationToken)
    {
        var scope = request.Scope is { IsUnscoped: false } ? request.Scope : null;

        var localStart = DateTime.SpecifyKind(DateTime.Today, DateTimeKind.Local);
        var fromUtc = localStart.ToUniversalTime();
        var toUtc = localStart.AddDays(1).ToUniversalTime();

        var logs = _database.GetAccessLogsInRange(fromUtc, toUtc)
            .Where(log => scope == null || scope.AllowsAccessEvent(log.CameraId ?? "", log.PersonId))
            .ToList();
        var plates = _database.GetPlateEventsInRange(fromUtc, toUtc)
            .Where(plate => scope == null || scope.AllowsPlateEvent(plate.CameraId ?? ""))
            .ToList();

        var allCameras = _database.GetCameras().ToList();
        var inScope = allCameras.Where(camera => scope == null || scope.AllowsCamera(camera.Name)).ToList();

        var health = _database.GetDeviceHealths()
            .GroupBy(row => row.DeviceId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                group => group.Key,
                group => group.OrderByDescending(row => row.LastSeenUtc).First(),
                StringComparer.OrdinalIgnoreCase);

        var facts = new List<CameraFactsDto>();
        foreach (var camera in inScope.Where(camera => camera.Enabled))
        {
            var ownLogs = logs.Where(log => SameCamera(log.CameraId, camera.Name)).ToList();
            var ownPlates = plates.Where(plate => SameCamera(plate.CameraId, camera.Name)).ToList();

            facts.Add(new CameraFactsDto(
                camera.Id,
                camera.Name,
                ActivityDevices.DisplayName(camera.Name),
                camera.Purpose ?? "",
                health.GetValueOrDefault(camera.Name),
                ownLogs.Count + ownPlates.Count,
                NewestPicture(ownLogs, ownPlates, allCameras)));
        }

        return Task.FromResult(new LiveBoardDto(
            TodayNumbers.From(logs, plates),
            facts,
            inScope.Count(camera => !camera.Enabled)));
    }

    private static bool SameCamera(string? stored, string name) =>
        string.Equals(stored, name, StringComparison.OrdinalIgnoreCase);

    /// <summary>The newest record of the camera today whose picture can still be shown.</summary>
    private ActivityRecordDto? NewestPicture(
        List<AccessLog> logs, List<PlateEvent> plates, List<CameraDevice> cameras)
    {
        var log = logs
            .Where(item => !item.EvidenceExpiredUtc.HasValue && FaceSnapshotFiles.IsSupported(item.SnapshotFile))
            .OrderByDescending(item => item.TimestampUtc)
            .ThenByDescending(item => item.Id)
            .FirstOrDefault();

        var plate = plates
            .Select(item => ActivityRecordMapper.From(item, cameras))
            .Where(record => record.EvidenceFile != null)
            .OrderByDescending(record => record.TimestampLocal)
            .ThenByDescending(record => record.RowId)
            .FirstOrDefault();

        ActivityRecordDto? face = null;
        if (log != null)
        {
            var person = log.PersonId is int id ? _database.GetPersonById(id) : null;
            face = ActivityRecordMapper.From(log, person, authorityRevoked: false, cameras);
        }

        if (face == null) return plate;
        if (plate == null) return face;
        return plate.TimestampLocal > face.TimestampLocal ? plate : face;
    }
}

/// <summary>The rules of today's numbers, kept pure so the tests can read them.</summary>
public static class TodayNumbers
{
    /// <summary>
    /// <paramref name="logs"/> and <paramref name="plates"/> are today's rows,
    /// already in scope and without test records.
    /// </summary>
    public static TodayNumbersDto From(IEnumerable<AccessLog> logs, IEnumerable<PlateEvent> plates)
    {
        var allLogs = logs as IReadOnlyCollection<AccessLog> ?? logs.ToList();
        var allPlates = plates as IReadOnlyCollection<PlateEvent> ?? plates.ToList();

        // A person seen ten times is one person. A sighting whose identity
        // is not verified names nobody.
        int knownPeople = allLogs
            .Where(log => log.IsMatch && log.PersonId.HasValue && !IdentityReview.IsCoverageReview(log.Category))
            .Select(log => log.PersonId!.Value)
            .Distinct()
            .Count();

        int watchlist =
            allLogs.Count(log => log.IsMatch && Is(log.Category, PersonCategory.Blacklist)) +
            allPlates.Count(plate => Is(plate.Category, PersonCategory.Blacklist));

        var access = allLogs
            .Where(log => ActivityRecordMapper.PanelOf(log.EventClassification) == ActivityPanelKind.Access)
            .ToList();

        return new TodayNumbersDto(
            knownPeople,
            watchlist,
            allPlates.Count,
            access.Count,
            access.Count(log => ActivityOutcomes.FromAccess(log.Decision, log.Direction) == ActivityOutcome.EntryGranted),
            access.Count(log => ActivityOutcomes.FromAccess(log.Decision, log.Direction) == ActivityOutcome.Exit));
    }

    private static bool Is(string? value, string expected) =>
        string.Equals(value?.Trim(), expected, StringComparison.OrdinalIgnoreCase);
}
