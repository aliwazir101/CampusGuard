using CampusGuard.Core.Application.Analytics.Queries;
using CampusGuard.Core.Domain.Entities;

namespace CampusGuard.Tests;

/// <summary>
/// AnalyticsAggregator is the pure shaping behind the analytics dashboard.
/// Timestamps are built at local NOON (well away from midnight) and
/// converted to UTC so the local-day bucketing is deterministic on any
/// machine timezone.
/// </summary>
public class AnalyticsAggregatorTests
{
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.Today);

    private static AccessLog Log(DateTime local, string decision = "Grant",
                                 string category = "Normal", string cam = "Cam1")
        => new AccessLog
        {
            TimestampUtc = DateTime.SpecifyKind(local, DateTimeKind.Local).ToUniversalTime(),
            Decision = decision,
            Category = category,
            CameraId = cam
        };

    private static DateTime NoonToday => DateTime.Today.AddHours(12);
    private static DateTime NoonDaysAgo(int d) => DateTime.Today.AddDays(-d).AddHours(12);

    [Fact]
    public void Totals_And_Decisions_Counted()
    {
        var logs = new[]
        {
            Log(NoonToday, "Grant"),
            Log(NoonToday, "Grant"),
            Log(NoonToday, "Reject"),
            Log(NoonToday, "Review"),
        };
        var a = AnalyticsAggregator.Build(logs, Today, 7);
        Assert.Equal(4, a.TotalEvents);
        Assert.Equal(2, a.Grants);
        Assert.Equal(1, a.Rejects);
        Assert.Equal(1, a.Reviews);
    }

    [Fact]
    public void Daily_BucketsByLocalDay_OrderedAscending()
    {
        var logs = new[]
        {
            Log(NoonToday), Log(NoonToday),
            Log(NoonDaysAgo(1)),
        };
        var a = AnalyticsAggregator.Build(logs, Today, 7);
        Assert.Equal(7, a.Daily.Count);
        Assert.Equal(Today, a.Daily[^1].Day);           // last bucket is today
        Assert.Equal(2, a.Daily[^1].Count);
        Assert.Equal(1, a.Daily[^2].Count);             // yesterday
        Assert.True(a.Daily[0].Day < a.Daily[^1].Day);  // ascending
    }

    [Fact]
    public void OutsideWindow_ExcludedFromEveryMetric()
    {
        var logs = new[]
        {
            Log(NoonToday),
            Log(NoonDaysAgo(10)),   // older than a 7-day window
        };
        var a = AnalyticsAggregator.Build(logs, Today, 7);
        Assert.Equal(1, a.TotalEvents);
        Assert.Equal(7, a.Daily.Count);
        Assert.Equal(1, a.Daily.Sum(d => d.Count));
    }

    [Fact]
    public void Categories_GroupedAndSortedByCountDesc()
    {
        var logs = new[]
        {
            Log(NoonToday, category: "Normal"),
            Log(NoonToday, category: "Normal"),
            Log(NoonToday, category: "Blacklist"),
        };
        var a = AnalyticsAggregator.Build(logs, Today, 7);
        Assert.Equal("Normal", a.Categories[0].Label);
        Assert.Equal(2, a.Categories[0].Count);
        Assert.Equal(1, a.Blacklist);
    }

    [Fact]
    public void TopCameras_RankedByCount()
    {
        var logs = new[]
        {
            Log(NoonToday, cam: "GateA"),
            Log(NoonToday, cam: "GateA"),
            Log(NoonToday, cam: "GateA"),
            Log(NoonToday, cam: "GateB"),
        };
        var a = AnalyticsAggregator.Build(logs, Today, 7);
        Assert.Equal("GateA", a.TopCameras[0].Label);
        Assert.Equal(3, a.TopCameras[0].Count);
        Assert.Equal("GateB", a.TopCameras[1].Label);
    }

    [Fact]
    public void TopCameras_CapsAtSix()
    {
        var logs = Enumerable.Range(0, 9)
            .Select(i => Log(NoonToday, cam: $"Cam{i}"))
            .ToArray();
        var a = AnalyticsAggregator.Build(logs, Today, 7);
        Assert.Equal(6, a.TopCameras.Count);
    }

    [Fact]
    public void Hourly_HasTwentyFourBucketsBucketedByHour()
    {
        var logs = new[] { Log(DateTime.Today.AddHours(9)) };
        var a = AnalyticsAggregator.Build(logs, Today, 7);
        Assert.Equal(24, a.Hourly.Count);
        Assert.Equal(1, a.Hourly[9].Count);
        Assert.Equal(0, a.Hourly[10].Count);
    }

    [Fact]
    public void EmptyLogs_SeedsZeroDailyBuckets()
    {
        var a = AnalyticsAggregator.Build(Array.Empty<AccessLog>(), Today, 5);
        Assert.Equal(0, a.TotalEvents);
        Assert.Equal(5, a.Daily.Count);
        Assert.All(a.Daily, d => Assert.Equal(0, d.Count));
        Assert.Equal(24, a.Hourly.Count);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1000, 90)]
    public void Days_IsClamped(int requested, int expectedBuckets)
    {
        var a = AnalyticsAggregator.Build(Array.Empty<AccessLog>(), Today, requested);
        Assert.Equal(expectedBuckets, a.Daily.Count);
    }
}
