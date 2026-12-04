using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Application.AccessLogs.Queries;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Users;
using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;

namespace CampusGuard.Core.Application.CameraMatches.Queries;

public record CameraMatchStatsDto(
    int DetectionsToday,
    int VerifiedToday,
    int HighConfidenceToday,
    int ReviewToday,
    int WatchlistToday,
    int UnknownToday
);

public record CameraMatchesResultDto(
    CameraMatchStatsDto Stats,
    List<AccessLogDto> Events
);

public record GetCameraMatchesQuery(int Count = 100, UserScope? Scope = null)
    : IRequest<CameraMatchesResultDto>;

/// <summary>
/// Returns only face-camera recognition events. RFID/card, barcode/QR,
/// visitor and other access-reader events may also be persisted in
/// AccessLogs, so they are deliberately excluded from this page.
/// </summary>
public class GetCameraMatchesQueryHandler
    : IRequestHandler<GetCameraMatchesQuery, CameraMatchesResultDto>
{
    private readonly IFaceDatabase _database;

    public GetCameraMatchesQueryHandler(IFaceDatabase database)
    {
        _database = database;
    }

    public Task<CameraMatchesResultDto> Handle(
        GetCameraMatchesQuery request,
        CancellationToken cancellationToken)
    {
        var persons = _database.GetPersons().ToDictionary(p => p.Id);
        var cameraPurposes = _database.GetCameras()
            .Where(c => !string.IsNullOrWhiteSpace(c.Name))
            .GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                g => g.Key,
                g => g.First().Purpose ?? string.Empty,
                StringComparer.OrdinalIgnoreCase);

        var localStart = DateTime.SpecifyKind(DateTime.Today, DateTimeKind.Local);
        var fromUtc = localStart.ToUniversalTime();
        var toUtc = localStart.AddDays(1).ToUniversalTime();

        var today = _database.GetAccessLogsInRange(fromUtc, toUtc)
            .Where(l => IsFaceCameraEvent(l.CameraId, cameraPurposes));

        if (request.Scope is { IsUnscoped: false })
        {
            today = today.Where(l => request.Scope!.AllowsAccessEvent(l.CameraId, l.PersonId));
        }

        var todayList = today.ToList();
        var authority = new AccessAuthorityProjection(_database);

        int fetch = Math.Max(request.Count * 10, 1000);
        IEnumerable<AccessLog> recent = _database.GetRecentAccessLogs(fetch)
            .Where(l => IsFaceCameraEvent(l.CameraId, cameraPurposes));

        if (request.Scope is { IsUnscoped: false })
        {
            recent = recent.Where(l => request.Scope!.AllowsAccessEvent(l.CameraId, l.PersonId));
        }

        var selected = recent.Take(request.Count).ToList();
        authority.Load(todayList.Concat(selected));
        var events = selected
            .Select(l => Map(l, persons) with { AccessAuthorityRevoked = authority.IsRevoked(l) })
            .ToList();

        var stats = new CameraMatchStatsDto(
            DetectionsToday: todayList.Count,
            VerifiedToday: todayList.Count(l => !authority.IsRevoked(l) && IsVerified(l)),
            HighConfidenceToday: todayList.Count(l => !authority.IsRevoked(l) && l.IsMatch && ToPercent(l.Similarity) >= 85d),
            ReviewToday: todayList.Count(l => authority.IsRevoked(l) || IsReview(l)),
            WatchlistToday: todayList.Count(l =>
                l.Category.Equals(PersonCategory.Blacklist, StringComparison.OrdinalIgnoreCase)),
            UnknownToday: todayList.Count(l => !l.IsMatch && !IdentityReview.IsCoverageReview(l.Category))
        );

        return Task.FromResult(new CameraMatchesResultDto(stats, events));
    }

    private static AccessLogDto Map(
        AccessLog log,
        IReadOnlyDictionary<int, Person> persons)
    {
        string name = "Unknown";
        string type = "Unknown";
        string registrationNo = "-";

        if (IdentityReview.IsCoverageReview(log.Category))
        {
            name = IdentityReview.Label;
            type = IdentityReview.Reason;
        }
        else if (log.PersonId.HasValue && persons.TryGetValue(log.PersonId.Value, out var person))
        {
            name = person.Name;
            type = person.PersonType;
            registrationNo = person.RegistrationNo;
        }
        else if (log.UnknownPersonId.HasValue)
        {
            name = $"Unknown #{log.UnknownPersonId.Value}";
        }

        return new AccessLogDto(
            log.Id,
            log.TimestampUtc.ToLocalTime(),
            name,
            type,
            registrationNo,
            log.CameraId,
            log.Similarity,
            log.IsMatch,
            log.Direction,
            log.LivenessVerified,
            log.LivenessScore,
            log.Decision,
            log.Category,
            log.ClipFile,
            log.PersonId,
            log.EventClassification,
            log.VerificationLevel,
            log.RelatedEventId,
            log.SnapshotFile,
            EvidenceExpiredUtc: log.EvidenceExpiredUtc);
    }

    public static bool IsFaceCameraEvent(
        string? sourceId,
        IReadOnlyDictionary<string, string>? cameraPurposes = null)
    {
        if (string.IsNullOrWhiteSpace(sourceId))
            return false;

        if (cameraPurposes != null && cameraPurposes.TryGetValue(sourceId, out var purpose))
        {
            if (purpose.Contains("anpr", StringComparison.OrdinalIgnoreCase) ||
                purpose.Contains("plate", StringComparison.OrdinalIgnoreCase) ||
                purpose.Contains("vehicle", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return purpose.Contains("face", StringComparison.OrdinalIgnoreCase) ||
                   purpose.Contains("both", StringComparison.OrdinalIgnoreCase) ||
                   string.IsNullOrWhiteSpace(purpose);
        }

        var value = sourceId.Trim();
        return !value.Contains("rfid", StringComparison.OrdinalIgnoreCase) &&
               !value.Contains("card", StringComparison.OrdinalIgnoreCase) &&
               !value.Contains("barcode", StringComparison.OrdinalIgnoreCase) &&
               !value.Contains("qr", StringComparison.OrdinalIgnoreCase) &&
               !value.Contains("uhf", StringComparison.OrdinalIgnoreCase) &&
               !value.Contains("visitor", StringComparison.OrdinalIgnoreCase) &&
               !value.Contains("reader", StringComparison.OrdinalIgnoreCase) &&
               !value.Contains("turnstile", StringComparison.OrdinalIgnoreCase) &&
               !value.Contains("manual", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsVerified(AccessLog log) =>
        log.IsMatch &&
        !log.Category.Equals(PersonCategory.Blacklist, StringComparison.OrdinalIgnoreCase) &&
        log.Decision.Equals("Grant", StringComparison.OrdinalIgnoreCase);

    // Same persisted-outcome rule as the Camera Matches page; similarity bands never decide review.
    private static bool IsReview(AccessLog log) =>
        CameraMatchOutcome.RequiresReview(CameraMatchOutcome.Classify(
            false,
            log.Category.Equals(PersonCategory.Blacklist, StringComparison.OrdinalIgnoreCase),
            log.Category,
            log.IsMatch,
            log.Decision,
            log.LivenessScore,
            log.LivenessVerified,
            log.VerificationLevel));

    private static double ToPercent(double score)
    {
        var value = score <= 1d ? score * 100d : score;
        return Math.Clamp(value, 0d, 100d);
    }
}
