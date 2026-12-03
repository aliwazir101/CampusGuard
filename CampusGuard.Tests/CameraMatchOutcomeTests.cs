using System.Net;
using System.Reflection;
using CampusGuard.Core.Application.AccessLogs.Queries;
using CampusGuard.Core.Application.CameraMatches;
using CampusGuard.Core.Application.CameraMatches.Queries;
using CampusGuard.Core.Application.Users;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Infrastructure.Persistence;
using CampusGuard.Web.Components.Pages;
using CampusGuard.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CampusGuard.Tests;

// Camera Matches badges, colours, filters, review counts and sorting follow the PERSISTED outcome;
// similarity is a separate score. Event #1265 (accepted Grant at 64.7%) is the motivating case.
public class CameraMatchOutcomeTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private const string Cam = "Laptop Cam [Group: Main Gates | Bldg: Laptop Cam | Floor: Laptop Cam | Dept: Laptop Cam]";

    private static AccessLogDto Row(int id, double similarity, bool isMatch, string decision, string category = "Normal",
        double? livenessScore = 0.84, bool livenessVerified = true, string verificationLevel = "Unverified", bool revoked = false) =>
        new(id, DateTime.Today.AddHours(9).AddMinutes(id % 60), isMatch ? "Ali" : "Unknown", "Student", isMatch ? "122" : "-", Cam,
            similarity, isMatch, "Entry", livenessVerified, livenessScore, decision, category, null, isMatch ? 2 : null,
            "Observation", verificationLevel, null, null, false, revoked);

    // Event #1265 exactly as persisted.
    private static AccessLogDto Event1265 => Row(1265, 0.6469263982320759, true, "Grant", livenessScore: 0.8423);

    public static TheoryData<string, AccessLogDto, string, string, bool> Cases => new()
    {
        { "accepted 55%", Row(1, 0.55, true, "Grant"), "MATCHED", "Matched", false },
        { "accepted 64.7% (#1265)", Event1265, "MATCHED", "Matched", false },
        { "accepted 69.9%", Row(3, 0.699, true, "Grant"), "MATCHED", "Matched", false },
        { "accepted 95%, face only", Row(4, 0.95, true, "Grant"), "MATCHED", "Matched", false },
        { "accepted, liveness not checked", Row(5, 0.6, true, "Grant", livenessScore: null, livenessVerified: false), "MATCHED", "Matched", false },
        { "accepted + credential verified", Row(6, 0.6, true, "Grant", verificationLevel: VerificationLevel.Verified), "VERIFIED", "Verified", false },
        { "accepted + correlated", Row(7, 0.6, true, "Grant", verificationLevel: VerificationLevel.Correlated), "VERIFIED", "Verified", false },
        { "accepted + inferred only", Row(8, 0.9, true, "Grant", verificationLevel: VerificationLevel.Inferred), "MATCHED", "Matched", false },
        { "manual review at 99%", Row(9, 0.99, true, "Review"), "REVIEW", "Review", true },
        { "manual review + credential", Row(10, 0.99, true, "Review", verificationLevel: VerificationLevel.Verified), "REVIEW", "Review", true },
        { "rejected at 95%", Row(11, 0.95, true, "Reject"), "REJECTED", "Review", true },
        { "liveness failed at 95%", Row(12, 0.95, true, "Grant", livenessScore: 0.21, livenessVerified: false), "REVIEW", "Review", true },
        { "unknown with high score", Row(13, 0.99, false, "Review", category: "Unknown"), "NO MATCH", "No Match", true },
        { "coverage incomplete", Row(14, 0.68, false, "Review", category: IdentityReview.CoverageIncomplete), "REVIEW", "Review", true },
        { "historical grant at 99%", Row(15, 0.99, true, "Grant", revoked: true), "HISTORICAL", "Review", true },
        { "watchlist", Row(16, 0.6, true, "Grant", category: "Blacklist"), "WATCHLIST", "Watchlist", false },
        { "unrecognised decision", Row(17, 0.99, true, "Pending"), "REVIEW", "Review", true },
    };

    private static CameraMatches Page(params AccessLogDto[] rows)
    {
        var page = new CameraMatches();
        void Set(string field, object value) => typeof(CameraMatches).GetField(field, Private)!.SetValue(page, value);
        Set("_ctx", new CurrentUserContext("isolated", "Admin", UserScope.Unscoped));
        Set("_matches", rows.ToList());
        Set("_stats", new CameraMatchStatsDto(rows.Length, 0, 0, 0, 0, 0));
        return page;
    }

    private static T Call<T>(CameraMatches page, string method, params object[] args) =>
        (T)typeof(CameraMatches).GetMethod(method, Private)!.Invoke(page, args)!;

    [Theory]
    [MemberData(nameof(Cases))]
    public void CAMSTATUS_BadgeFilterAndReviewFollowThePersistedOutcome(string name, AccessLogDto row, string badge, string bucket, bool review)
    {
        var page = Page(row);
        Assert.True(badge == Call<string>(page, "MatchStatus", row), $"{name}: badge {Call<string>(page, "MatchStatus", row)}");
        Assert.Equal(bucket, Call<string>(page, "FilterStatus", row));
        Assert.Equal(review, Call<bool>(page, "IsReview", row));
    }

    [Fact]
    public void CAMSTATUS_SimilarityNeverDecidesTheOutcome()
    {
        foreach (double score in new[] { 0.01, 0.42, 0.55, 0.6469, 0.70, 0.85, 0.999 })
        {
            Assert.Equal(CameraMatchOutcomeKind.Matched, CameraMatchOutcome.Classify(false, false, "Normal", true, "Grant", 0.9, true, "Unverified"));
            var accepted = Row(100, score, true, "Grant"); var review = Row(101, score, true, "Review"); var unknown = Row(102, score, false, "Review", "Unknown");
            var page = Page(accepted, review, unknown);
            Assert.Equal("MATCHED", Call<string>(page, "MatchStatus", accepted));
            Assert.Equal("REVIEW", Call<string>(page, "MatchStatus", review));
            Assert.Equal("NO MATCH", Call<string>(page, "MatchStatus", unknown));
        }
    }

    [Fact]
    public void CAMSTATUS_FilterCountAndSortAgreeWithTheBadges()
    {
        var rows = Cases.Select(c => (AccessLogDto)c[1]).ToArray();
        var page = Page(rows);
        typeof(CameraMatches).GetMethod("RecalculateSecurityStats", Private)!.Invoke(page, null);
        var stats = (CameraMatchStatsDto)typeof(CameraMatches).GetField("_stats", Private)!.GetValue(page)!;
        Assert.Equal(rows.Count(r => Call<bool>(page, "IsReview", r)), stats.ReviewToday);
        Assert.Equal(rows.Count(r => Call<string>(page, "FilterStatus", r) is "Review" or "No Match"), stats.ReviewToday);

        void SetStatus(string s) => typeof(CameraMatches).GetField("_selectedStatus", Private)!.SetValue(page, s);
        List<AccessLogDto> Filtered() => (List<AccessLogDto>)typeof(CameraMatches).GetProperty("FilteredMatches", Private)!.GetValue(page)!;
        foreach (var (status, badges) in new[] { ("Matched", new[] { "MATCHED" }), ("Verified", new[] { "VERIFIED" }),
                     ("Review", new[] { "REVIEW", "REJECTED", "HISTORICAL" }), ("No Match", new[] { "NO MATCH" }), ("Watchlist", new[] { "WATCHLIST" }) })
        {
            SetStatus(status);
            var shown = Filtered();
            Assert.NotEmpty(shown);
            Assert.All(shown, r => Assert.Contains(Call<string>(page, "MatchStatus", r), badges));
            Assert.Equal(rows.Count(r => badges.Contains(Call<string>(page, "MatchStatus", r))), shown.Count);
        }
        Assert.Contains(Event1265.Id, rows.Where(r => Call<string>(page, "FilterStatus", r) == "Matched").Select(r => r.Id));

        Assert.Equal(0, Call<int>(page, "SecurityPriority", Event1265));                  // accepted match is not review-priority
        Assert.Equal(2, Call<int>(page, "SecurityPriority", rows.Single(r => r.Id == 9)));  // manual review
        Assert.Equal(3, Call<int>(page, "SecurityPriority", rows.Single(r => r.Id == 13))); // genuine unknown
        Assert.Equal(4, Call<int>(page, "SecurityPriority", rows.Single(r => r.Id == 16))); // watchlist
    }

    public sealed class MarkupProbe : ComponentBase
    {
        [Parameter] public ComponentBase Page { get; set; } = null!;
        protected override void BuildRenderTree(RenderTreeBuilder builder) =>
            Page.GetType().GetMethod("BuildRenderTree", Private)!.Invoke(Page, new object[] { builder });
    }

    [Fact]
    public async Task CAMSTATUS_Event1265RendersMatchedWithItsScoreAndAcceptedDecision()
    {
        var page = Page(Event1265);
        using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        string html = await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<MarkupProbe>(
            ParameterView.FromDictionary(new Dictionary<string, object?> { [nameof(MarkupProbe.Page)] = page }))).ToHtmlString());
        html = WebUtility.HtmlDecode(html);
        if (Environment.GetEnvironmentVariable("CAMPUSGUARD_CAMSTATUS_EVIDENCE_DIR") is { Length: > 0 } dir)
        {
            Directory.CreateDirectory(dir);
            await File.WriteAllTextAsync(Path.Combine(dir, "event-1265-after.html"), html);
        }
        Assert.Matches("md-feed-security-status matched\"[^>]*>MATCHED</b>", html);   // feed badge + class
        Assert.Matches("md-detail-state matched\"[^>]*>MATCHED</span>", html);        // detail badge + class
        Assert.Matches("<b[^>]*>MATCHED</b>", html);                                  // match column (scoped CSS attribute allowed)
        Assert.Contains("64.7%", html);                                               // similarity still visible
        Assert.Matches("<small[^>]*>Moderate</small>", html);                         // score descriptor, not a decision
        Assert.Contains("Identity match was accepted by the current verification policy.", html);
        Assert.Contains("Camera observation only", html);                            // not formal access
        Assert.DoesNotContain(">REVIEW<", html);
        Assert.DoesNotContain(">VERIFIED<", html);
    }

    [Fact]
    public async Task CAMSTATUS_QueryReviewCountUsesThePersistedOutcome()
    {
        var db = new MockFaceDatabase();
        var handler = new GetCameraMatchesQueryHandler(db);
        var before = (await handler.Handle(new(), default)).Stats;
        AccessLog Log(double s, bool match, string decision, string category = "Normal", double? live = 0.9, bool liveOk = true) => new()
        {
            TimestampUtc = DateTime.UtcNow, PersonId = match ? 2 : null, CameraId = "Review Cam", Similarity = s, IsMatch = match,
            Decision = decision, Category = category, LivenessScore = live, LivenessVerified = liveOk, Direction = "Entry",
            EventClassification = "Observation", VerificationLevel = "Unverified"
        };
        db.SaveAccessLog(Log(0.6469, true, "Grant"));                                  // #1265-like: accepted, NOT review
        db.SaveAccessLog(Log(0.95, true, "Grant"));                                    // accepted, NOT review
        db.SaveAccessLog(Log(0.99, true, "Review"));                                   // review
        db.SaveAccessLog(Log(0.95, true, "Reject"));                                   // review
        db.SaveAccessLog(Log(0.95, true, "Grant", live: 0.2, liveOk: false));          // liveness failed: review
        db.SaveAccessLog(Log(0.99, false, "Review", "Unknown"));                       // unknown: review
        db.SaveAccessLog(Log(0.68, false, "Review", IdentityReview.CoverageIncomplete)); // coverage: review
        var after = (await handler.Handle(new(), default)).Stats;
        Assert.Equal(before.DetectionsToday + 7, after.DetectionsToday);
        Assert.Equal(before.ReviewToday + 5, after.ReviewToday);
        Assert.Equal(before.UnknownToday + 1, after.UnknownToday);
    }
}
