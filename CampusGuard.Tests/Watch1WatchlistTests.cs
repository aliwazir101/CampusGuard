using CampusGuard.Core.Application.Activity;
using CampusGuard.Core.Application.Alerts;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Dashboard;
using CampusGuard.Core.Application.SystemHealth;
using CampusGuard.Core.Application.Users;
using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Infrastructure.Persistence;
using CampusGuard.Web.Components.Pages;
using CampusGuard.Web.Components.UI;
using CampusGuard.Web.Navigation;
using CampusGuard.Web.Services;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.Logging.Abstractions;

namespace CampusGuard.Tests;

/// <summary>
/// WATCH-1 (UI-PLAN 5.10a, P5a, owner's evening notes 2026-12-12): a watchlist
/// sighting must stand out. Colours by meaning (one helper), the red strip under
/// the top bar (the bell's own read), and Live's first line. Read only.
/// </summary>
public class Watch1WatchlistTests
{
    private const string TestGate = "Test Gate";
    private const string OtherGate = "Other Gate";

    // ---- the colour helper: one case per meaning ---------------------------

    [Theory]
    [InlineData(ActivityOutcome.Watchlist, "Blacklist", true, Meaning.Watchlist, Tone.Danger)]
    [InlineData(ActivityOutcome.WatchlistPlate, "Blacklist", true, Meaning.Watchlist, Tone.Danger)]
    [InlineData(ActivityOutcome.Recognised, "VIP", false, Meaning.Vip, Tone.Vip)]
    [InlineData(ActivityOutcome.Recognised, "Normal", false, Meaning.Recognised, Tone.Success)]
    [InlineData(ActivityOutcome.UnknownPerson, "Unknown", false, Meaning.Unknown, Tone.Neutral)]
    [InlineData(ActivityOutcome.NeedsReview, "Normal", false, Meaning.NeedsLook, Tone.Warning)]
    [InlineData(ActivityOutcome.IdentityUnverified, "Normal", false, Meaning.NeedsLook, Tone.Warning)]
    [InlineData(ActivityOutcome.PlateRead, "Normal", false, Meaning.None, Tone.Plate)]
    public void EveryMeaning_HasItsOneColour(ActivityOutcome outcome, string category, bool isWatchlist, Meaning meaning, Tone tone)
    {
        Assert.Equal(meaning, Meanings.Of(outcome, category, isWatchlist));
        Assert.Equal(tone, Meanings.ToneOf(meaning, ActivityView.ToneOf(outcome)));
    }

    [Fact]
    public void TheMeanings_AreRedGreenPurpleGreyAndAmber_AndAmberIsOnlyForNeedsALook()
    {
        Assert.Equal(Tone.Danger, Meanings.ToneOf(Meaning.Watchlist));
        Assert.Equal(Tone.Success, Meanings.ToneOf(Meaning.Recognised));
        Assert.Equal(Tone.Vip, Meanings.ToneOf(Meaning.Vip));
        Assert.Equal(Tone.Neutral, Meanings.ToneOf(Meaning.Unknown));
        Assert.Equal(Tone.Warning, Meanings.ToneOf(Meaning.NeedsLook));
        Assert.Equal(Tone.Exit, Meanings.ToneOf(Meaning.None, Tone.Exit));
        Assert.Equal("WATCHLIST", Meanings.WatchlistWord);

        // A watchlist category wins over every outcome; VIP needs the person to be recognised.
        Assert.Equal(Meaning.Watchlist, Meanings.Of(ActivityOutcome.Recognised, "Blacklist", isWatchlist: true));
        Assert.Equal(Meaning.Unknown, Meanings.Of(ActivityOutcome.UnknownPerson, "VIP"));
        Assert.True(Meanings.IsVip(" vip "));
    }

    [Theory]
    [InlineData("Blacklist face detected: Attique at Test Gate.", Meaning.Watchlist)]
    [InlineData("Blacklist plate hit at camera 'ANPR': read 'ABC123', score 0.91, observed at 2026-12-12T16:18:00Z. Verify evidence before acting.", Meaning.Watchlist)]
    [InlineData("VIP face detected: Sana at Test Gate.", Meaning.Vip)]
    [InlineData("Camera 'Test Gate' offline: no frame since 16:00 (18 min).", Meaning.None)]
    public void AnAlert_HasItsMeaningFromItsKind_AndOthersKeepTheirSeverityColour(string message, Meaning meaning)
    {
        var reading = AlertReader.Read(message, TestGate, "High");

        Assert.Equal(meaning, Meanings.Of(reading.Kind));
        Assert.Equal(meaning == Meaning.Watchlist, reading.IsWatchlist);
        var severity = AlertsView.ToneOf(reading.Severity);
        Assert.Equal(meaning == Meaning.None ? severity : Meanings.ToneOf(meaning), Meanings.ToneOf(reading, severity));
    }

    [Fact]
    public void TheVipTone_HasTokensInBothThemes()
    {
        string shell = Source("CampusGuard.Web", "wwwroot", "css", "campusguard-ui1-shell.css");
        int dark = shell.IndexOf("html[data-theme=\"dark\"] {", StringComparison.Ordinal);
        Assert.True(dark > 0);

        foreach (string token in new[] { "--ui-vip:", "--ui-tone-vip-tint:", "--ui-tone-vip-line:", "--ui-row-watch:" })
        {
            Assert.True(shell.IndexOf(token, StringComparison.Ordinal) is int light && light >= 0 && light < dark, token + " (light)");
            Assert.True(shell.IndexOf(token, dark, StringComparison.Ordinal) > dark, token + " (dark)");
        }
        Assert.Contains("--ui-tone-vip-fill:", shell);
        Assert.Equal("--ui-vip", Tone.Vip.InkToken());
    }

    // ---- the strip under the top bar ---------------------------------------

    [Fact]
    public async Task TheStrip_NamesAnOpenWatchlistAlert_AndGoesAfterTheAcknowledgement()
    {
        var db = new MockFaceDatabase();
        var at = DateTime.Today.AddHours(16).AddMinutes(18);
        int alert = WatchlistAlert(db, "Attique", at, Sighting(db, TestGate));
        db.SaveAlert(new Alert { TimestampUtc = at.ToUniversalTime(), AlertSource = TestGate, Message = "Some other alert", AlertLevel = "High" });

        var counter = Counter(db, new CurrentActor("admin", AccessControl.Admin), UserScope.Unscoped);
        int changes = 0;
        counter.Changed += () => changes++;
        await counter.RefreshAsync();

        var open = counter.OpenWatchlist;
        var one = Assert.Single(open);
        Assert.Equal(alert, one.AlertId);
        Assert.Equal(2, counter.Count);             // the bell counts both; the strip names the watchlist one
        Assert.Equal("Watchlist: Attique at Test Gate, 16:18", WatchlistStripText.Line(open, at.Date.AddHours(20)));
        Assert.Equal("Open alert", WatchlistStripText.LinkWords(open));
        Assert.Equal("/alerts?alertId=" + alert, WatchlistStripText.Href(open));

        Assert.True(db.AcknowledgeAlert(alert));
        await counter.RefreshAsync();

        Assert.Empty(counter.OpenWatchlist);
        Assert.Equal("", WatchlistStripText.Line(counter.OpenWatchlist, at));
        Assert.Equal(2, changes);
    }

    [Fact]
    public async Task MoreThanOne_IsCounted_AndOpensTheAlertsPage()
    {
        var db = new MockFaceDatabase();
        var at = DateTime.Today.AddHours(16).AddMinutes(18);
        WatchlistAlert(db, "Attique", at, Sighting(db, TestGate));
        WatchlistAlert(db, "Bilal", at.AddMinutes(-3), Sighting(db, TestGate));

        var counter = Counter(db, new CurrentActor("operator", AccessControl.Operator), UserScope.Unscoped);
        await counter.RefreshAsync();

        Assert.Equal(2, counter.OpenWatchlist.Count);
        Assert.Equal("Attique", counter.OpenWatchlist[0].Who);     // newest first
        Assert.Equal("2 watchlist alerts not acknowledged", WatchlistStripText.Line(counter.OpenWatchlist, at));
        Assert.Equal("Open alerts", WatchlistStripText.LinkWords(counter.OpenWatchlist));
        Assert.Equal("/alerts", WatchlistStripText.Href(counter.OpenWatchlist));
    }

    [Fact]
    public async Task TheStrip_FollowsTheAlertsPagesScope()
    {
        var db = new MockFaceDatabase();
        WatchlistAlert(db, "Attique", DateTime.Now, Sighting(db, TestGate));

        var inScope = Counter(db, new CurrentActor("op1", AccessControl.Operator), new UserScope(false, [TestGate], [], "op1"));
        var outOfScope = Counter(db, new CurrentActor("op2", AccessControl.Operator), new UserScope(false, [OtherGate], [], "op2"));
        await inScope.RefreshAsync();
        await outOfScope.RefreshAsync();

        Assert.Single(inScope.OpenWatchlist);
        Assert.Empty(outOfScope.OpenWatchlist);
        Assert.Equal(0, outOfScope.Count);
    }

    [Theory]
    [InlineData("viewer", AccessControl.Viewer)]    // may not open the Alerts page
    [InlineData("", "")]                            // signed out
    public async Task TheStrip_IsHidden_ForAnAccountThatMayNotOpenAlerts_AndWhenSignedOut(string username, string role)
    {
        var db = new MockFaceDatabase();
        WatchlistAlert(db, "Attique", DateTime.Now, Sighting(db, TestGate));

        var counter = Counter(db, new CurrentActor(username, role), UserScope.Unscoped);
        await counter.RefreshAsync();

        Assert.Empty(counter.OpenWatchlist);
        Assert.Null(counter.Count);
    }

    [Fact]
    public void TheStrip_IsInTheLayoutForSignedInUsersOnly_UnderTheTopBar()
    {
        string layout = Source("CampusGuard.Web", "Components", "Layout", "MainLayout.razor");
        int header = layout.IndexOf("</header>", StringComparison.Ordinal);
        int strip = layout.IndexOf("<WatchlistStrip />", StringComparison.Ordinal);
        Assert.True(header > 0 && strip > header);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(layout, "<WatchlistStrip />"));

        string before = layout[..strip];
        Assert.True(before.LastIndexOf("<Authorized>", StringComparison.Ordinal) > before.LastIndexOf("</Authorized>", StringComparison.Ordinal));

        string component = Source("CampusGuard.Web", "Components", "Layout", "WatchlistStrip.razor");
        Assert.Contains("OpenAlerts.OpenWatchlist", component);
        Assert.Contains("OpenAlerts.Changed += OnChanged", component);
        Assert.Contains("OpenAlerts.Changed -= OnChanged", component);
        Assert.DoesNotContain("Mediator", component);              // no read of its own: the bell's
    }

    // ---- Live: the first line ----------------------------------------------

    [Fact]
    public void AnOpenWatchlistAlert_IsLivesFirstLine_AndRed_EvenAboveAStoppedWorker()
    {
        var now = DateTime.Now;
        var watchlist = Item(7, "Blacklist face detected: Attique at Test Gate.", "High", now.AddMinutes(-2));
        var critical = Item(8, "Camera 'Other Gate' offline: no frame since 10:00 (90 min).", "Critical", now.AddMinutes(-90));
        var worker = new HealthBannerItem(HealthBannerSeverity.Critical, HealthEpisodeKind.WorkerStale, "Vision Worker",
            "Vision Worker not responding", "No heartbeat.", DateTime.UtcNow.AddMinutes(-6));

        var list = NeedsAttention.Build([critical, watchlist], [worker], now);

        var first = list.Shown[0];
        Assert.True(first.IsWatchlist);
        Assert.Equal(7, first.AlertId);
        Assert.Equal(NeedsAttention.WatchlistBadge, first.Badge);
        Assert.Equal("Watchlist match: Attique", first.Title);
        Assert.Equal(Tone.Danger, LiveView.ToneOf(first));
        Assert.Equal(Tone.Danger, LiveView.CountTone(list));
        Assert.Equal(new BoardAction("Open alert", "/alerts?alertId=7"), LiveView.ActionOf(first, AccessControl.Operator));
        Assert.Equal(AttentionKind.Service, list.Shown[1].Kind);
        Assert.All(list.Shown.Skip(1), item => Assert.False(item.IsWatchlist));

        // An acknowledged watchlist alert is not a line at all.
        var done = Item(9, "Blacklist face detected: Attique at Test Gate.", "High", now, acknowledged: true);
        Assert.DoesNotContain(NeedsAttention.Build([done], [], now).Shown, item => item.AlertId == 9);

        string page = Source("CampusGuard.Web", "Components", "Pages", "Live.razor");
        Assert.Contains("<li class=\"lv-need @(item.IsWatchlist ? \"is-watchlist\" : \"\")\"", page);
        Assert.Contains(".lv-need.is-watchlist", Source("CampusGuard.Web", "Components", "Pages", "Live.razor.css"));
    }

    // ---- the pages use the one helper --------------------------------------

    [Fact]
    public void AllActivityLiveAndAlerts_MarkAWatchlistRecord_WithTheOneHelper()
    {
        string activity = Source("CampusGuard.Web", "Components", "Pages", "Activity.razor");
        Assert.Contains("RowAlarm=\"ActivityView.IsFlagged\"", activity);
        Assert.Contains("<article class=\"act-rec @(watchlist ? \"is-watchlist\" : \"\")", activity);
        Assert.Contains("<span class=\"act-watchmark\">@Meanings.WatchlistWord</span>", activity);
        Assert.DoesNotContain("ActivityView.ToneOf(record.Outcome)", activity);

        string live = Source("CampusGuard.Web", "Components", "Pages", "Live.razor");
        Assert.Contains("<li class=\"lv-row @(watchlist ? \"is-watchlist\" : \"\")", live);
        Assert.DoesNotContain("ActivityView.ToneOf(record.Outcome)", live);

        string alerts = Source("CampusGuard.Web", "Components", "Pages", "Alerts.razor");
        Assert.Contains("@(watchlist ? \"is-watchlist\" : \"\")", alerts);
        Assert.Contains("<div class=\"alr-strip @(reading.IsWatchlist ? \"is-watchlist\" : \"\")\"", alerts);
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(alerts, "Meanings.ToneOf\\(").Count);

        Assert.True(ActivityView.IsFlagged(Record(ActivityOutcome.Watchlist, "Blacklist", true)));
        Assert.False(ActivityView.IsFlagged(Record(ActivityOutcome.UnknownPerson, "Unknown", false)));
        Assert.Equal(Tone.Vip, ActivityView.ToneOf(Record(ActivityOutcome.Recognised, "VIP", false)));
        Assert.Equal(Tone.Success, ActivityView.ToneOf(Record(ActivityOutcome.Recognised, "Normal", false)));
    }

    // ---- helpers -----------------------------------------------------------

    private static int Sighting(MockFaceDatabase db, string camera) => db.SaveAccessLog(new AccessLog
    {
        TimestampUtc = DateTime.UtcNow, PersonId = 1, CameraId = camera, Similarity = 0.81, IsMatch = true,
        Direction = "Entry", Decision = "Reject", Category = PersonCategory.Blacklist,
        EventClassification = EventClassification.Observation, VerificationLevel = VerificationLevel.Unverified
    });

    private static int WatchlistAlert(MockFaceDatabase db, string name, DateTime atLocal, int accessLogId) =>
        db.SaveAlert(new Alert
        {
            TimestampUtc = atLocal.ToUniversalTime(), AlertSource = TestGate, AlertLevel = "Critical",
            Message = $"Blacklist face detected: {name} at {TestGate}.", AccessLogId = accessLogId
        });

    private static AlertItem Item(int id, string message, string level, DateTime atLocal, bool acknowledged = false) =>
        AlertBoard.Read([new AlertDto(id, atLocal.ToUniversalTime(), atLocal, TestGate, message, level, acknowledged, null)])[0];

    private static ActivityRecordDto Record(ActivityOutcome outcome, string category, bool isWatchlist) => new(
        "F1", 1, DateTime.Now, ActivityPanelKind.Observations, ActivityDeviceKind.Camera, TestGate, TestGate,
        ActivitySubjectKind.Person, "Attique", 1, "", "", "Entry", "", category, outcome, null, null, false, false, isWatchlist, null);

    private static OpenAlertCounter Counter(MockFaceDatabase db, CurrentActor actor, UserScope scope)
    {
        var mediator = new FakeMediator(db, scope);
        return new OpenAlertCounter(mediator, new CurrentUserScopeService(new SignedOutState(), mediator, new FakeActor(actor)),
            NullLogger<OpenAlertCounter>.Instance);
    }

    private static string Source(params string[] parts)
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null && !File.Exists(Path.Combine(current.FullName, "CampusGuard.slnx")))
            current = current.Parent;
        Assert.NotNull(current);
        return File.ReadAllText(Path.Combine([current!.FullName, .. parts]));
    }

    private sealed class SignedOutState : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() =>
            Task.FromResult(new AuthenticationState(new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity())));
    }

    private sealed class FakeActor(CurrentActor actor) : ICurrentActor
    {
        public Task<CurrentActor> GetAsync(CancellationToken cancellationToken = default) => Task.FromResult(actor);
    }

    /// <summary>The scope query answers with a fixed scope; the alert query runs the real handler (and its scope rules).</summary>
    private sealed class FakeMediator(MockFaceDatabase db, UserScope scope) : IMediator
    {
        public async Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            if (request is GetUserScopeQuery)
                return (TResponse)(object)scope;

            var query = Assert.IsType<GetRecentAlertsQuery>(request);
            var alerts = await new GetRecentAlertsQueryHandler(db).Handle(query, cancellationToken);
            return (TResponse)(object)alerts;
        }
    }
}
