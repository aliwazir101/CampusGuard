using CampusGuard.Core.Application.AccessLogs.Queries;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Users;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;

namespace CampusGuard.Core.Application.Analytics.Queries;

public record DayBucket(DateOnly Day, int Count);
public record LabeledCount(string Label, int Count);
public record HourBucket(int Hour, int Count);

/// <summary>
/// Everything the analytics dashboard renders, all derived from one
/// windowed read of the access log. These are DETECTION counts (every
/// row the cameras logged in the window), not a claim about formal
/// entries - the Entry/Exit KPIs remain the authority for that. Keeping
/// the shaping in a pure aggregator (below) means the dashboard shows
/// exactly what the data says and the maths is unit-tested.
/// </summary>
public record AnalyticsDto(
    int TotalEvents,
    int Grants,
    int Reviews,
    int Rejects,
    int Blacklist,
    int Unknown,
    IReadOnlyList<DayBucket> Daily,
    IReadOnlyList<LabeledCount> Categories,
    IReadOnlyList<LabeledCount> TopCameras,
    IReadOnlyList<HourBucket> Hourly,
    int RevokedHistoricalObservations = 0);

/// <summary>
/// Pure shaping of access-log rows into the dashboard series. No database,
/// no clock - the caller passes the rows and the "today" anchor, so every
/// bucket is deterministic and directly testable.
/// </summary>
public static class AnalyticsAggregator
{
    public static AnalyticsDto Build(IReadOnlyList<AccessLog> logs, DateOnly today, int days, IReadOnlySet<int>? revokedObservationIds = null)
    {
        days = Math.Clamp(days, 1, 90);

        // Seed every day in the window to zero so quiet days render as
        // empty bars rather than vanishing and compressing the axis.
        var dayCounts = new Dictionary<DateOnly, int>();
        for (int i = 0; i < days; i++)
            dayCounts[today.AddDays(-i)] = 0;

        var hourCounts = new int[24];
        var catCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var camCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        int total = 0, grants = 0, reviews = 0, rejects = 0, blacklist = 0, unknown = 0, historical = 0;

        foreach (var l in logs)
        {
            var localDt = l.TimestampUtc.ToLocalTime();
            var day = DateOnly.FromDateTime(localDt);
            if (!dayCounts.ContainsKey(day))
                continue; // outside the window - excluded from every metric

            dayCounts[day]++;
            total++;
            hourCounts[localDt.Hour]++;

            if (revokedObservationIds?.Contains(l.Id) == true) historical++;
            else switch ((l.Decision ?? "").Trim().ToLowerInvariant())
            {
                case "grant": grants++; break;
                case "review": reviews++; break;
                case "reject": rejects++; break;
            }

            string cat = string.IsNullOrWhiteSpace(l.Category) ? "Normal" : l.Category.Trim();
            catCounts[cat] = catCounts.GetValueOrDefault(cat) + 1;
            if (string.Equals(cat, "Blacklist", StringComparison.OrdinalIgnoreCase)) blacklist++;
            if (string.Equals(cat, "Unknown", StringComparison.OrdinalIgnoreCase)) unknown++;

            string cam = string.IsNullOrWhiteSpace(l.CameraId) ? "(unknown)" : l.CameraId.Trim();
            camCounts[cam] = camCounts.GetValueOrDefault(cam) + 1;
        }

        var daily = dayCounts
            .OrderBy(kv => kv.Key)
            .Select(kv => new DayBucket(kv.Key, kv.Value))
            .ToList();

        var categories = catCounts
            .OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .Select(kv => new LabeledCount(kv.Key, kv.Value))
            .ToList();

        var topCameras = camCounts
            .OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .Take(6)
            .Select(kv => new LabeledCount(kv.Key, kv.Value))
            .ToList();

        var hourly = Enumerable.Range(0, 24)
            .Select(h => new HourBucket(h, hourCounts[h]))
            .ToList();

        return new AnalyticsDto(total, grants, reviews, rejects, blacklist, unknown,
            daily, categories, topCameras, hourly, historical);
    }
}

public record GetAnalyticsQuery(int Days = 14, UserScope? Scope = null) : IRequest<AnalyticsDto>;

public class GetAnalyticsQueryHandler : IRequestHandler<GetAnalyticsQuery, AnalyticsDto>
{
    private readonly IFaceDatabase _database;

    public GetAnalyticsQueryHandler(IFaceDatabase database)
    {
        _database = database;
    }

    public Task<AnalyticsDto> Handle(GetAnalyticsQuery request, CancellationToken cancellationToken)
    {
        int days = Math.Clamp(request.Days, 1, 90);
        var today = DateOnly.FromDateTime(DateTime.Now);

        // The window is the last `days` LOCAL calendar days. Convert the
        // local start-of-window to UTC before querying (Pakistan is UTC+5;
        // comparing a local date against stored UTC directly would clip
        // hours off the edge).
        var windowStartLocal = DateTime.SpecifyKind(
            today.AddDays(-(days - 1)).ToDateTime(TimeOnly.MinValue), DateTimeKind.Local);
        var fromUtc = windowStartLocal.ToUniversalTime();
        var toUtc = DateTime.UtcNow.AddMinutes(1);

        bool scoped = request.Scope is { IsUnscoped: false };
        // P7b: analytics totals are official numbers - real-only.
        var logs = _database.GetAccessLogsInRange(fromUtc, toUtc, includeSimulated: false)
            .Where(l => !scoped || request.Scope!.AllowsAccessEvent(l.CameraId, l.PersonId))
            .ToList();

        var authority = new AccessAuthorityProjection(_database);
        authority.Load(logs);
        var revoked = logs.Where(authority.IsRevoked).Select(l => l.Id).ToHashSet();
        return Task.FromResult(AnalyticsAggregator.Build(logs, today, days, revoked));
    }
}
