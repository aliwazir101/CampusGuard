using System.Text.RegularExpressions;
using CampusGuard.Core.Application.Activity;
using CampusGuard.Core.Application.Activity.Queries;
using CampusGuard.Core.Application.Alerts;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Dashboard;
using CampusGuard.Core.Application.SystemHealth;
using CampusGuard.Core.Application.Users;
using CampusGuard.Core.Application.Visitors;
using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Web.Components.Pages;
using CampusGuard.Web.Components.UI;
using CampusGuard.Web.Services;

namespace CampusGuard.Tests;

/// <summary>
/// UI-4 step 2: the Live page. Source contracts (route, roles, live updates,
/// guarded class names, a rule for every class), the words and links of
/// LiveView, and the page rendered against a temporary database for each role.
/// </summary>
public class Ui4LivePageTests
{
    private const string GateA = Ui4PageHost.GateA;
    private const string GateB = Ui4PageHost.GateB;

    private static string PageSource() => Ui4PageHost.Source("CampusGuard.Web", "Components", "Pages", "Live.razor");
    private static string SheetSource() => Ui4PageHost.Source("CampusGuard.Web", "Components", "Pages", "Live.razor.css");

    // ====================================================================
    // Source contracts
    // ====================================================================

    [Fact]
    public void ThePage_IsAtLive_ForEveryRole()
    {
        string page = PageSource();

        Assert.Contains("@page \"/live\"", page);
        Assert.Contains("@rendermode InteractiveServer", page);
        Assert.Contains("@attribute [Microsoft.AspNetCore.Authorization.Authorize]", page);
        Assert.DoesNotContain("Roles =", page);                             // every signed-in role
        Assert.Equal("Live", LiveView.Title);
        Assert.Equal("What needs attention now, and what the cameras see.", LiveView.Purpose);
        Assert.Contains("<PageHeader Title=\"@LiveView.Title\" Purpose=\"@LiveView.Purpose\">", page);
    }

    [Fact]
    public void ThePage_UpdatesLive_TheWayAllActivityDoes()
    {
        string page = PageSource();
        string markup = page[..page.IndexOf("@code {", StringComparison.Ordinal)];
        string code = page[page.IndexOf("@code {", StringComparison.Ordinal)..];

        // The in-process feed, with this circuit's CURRENT database scope before every delivery.
        Assert.Contains("LiveFeed.SubscribeAccessEvents(\"Live\", ScopeService.ReadLiveScopeAsync, OnLiveAccessEventAsync)", code);
        Assert.Contains("LiveFeed.SubscribePlateEvents(\"Live\", ScopeService.ReadLiveScopeAsync, OnLivePlateEventAsync)", code);
        Assert.DoesNotContain("HubConnection", page);

        // One timer, once a second; a reload never faster than every 10 seconds.
        Assert.Single(Regex.Matches(code, @"new PeriodicTimer\(TimeSpan\.FromSeconds\(1\)\)"));
        Assert.Contains("_reloadSeconds = Math.Max(Settings.Value.RefreshSeconds, 10);", code);
        Assert.Contains("if (++_sinceReload >= _reloadSeconds)", code);
        Assert.DoesNotContain("System.Threading.Timer", code);

        // One render per tick at most, and nothing is read while rendering.
        Assert.Single(Regex.Matches(code[code.IndexOf("private async Task TickAsync()", StringComparison.Ordinal)..], @"StateHasChanged\(\);"));
        Assert.DoesNotContain("Mediator.Send", markup);
        Assert.DoesNotContain("Database.", markup);
        Assert.DoesNotContain("HealthWatch.Current", markup);

        // Leaving the page ends all of it.
        string dispose = code[code.IndexOf("public void Dispose()", StringComparison.Ordinal)..];
        Assert.Contains("LiveFeed.PublisherStateChanged -= OnPublisherStateChanged;", dispose);
        Assert.Contains("HealthWatch.Changed -= OnHealthChanged;", dispose);
        Assert.Contains("_accessSubscription?.Dispose();", dispose);
        Assert.Contains("_plateSubscription?.Dispose();", dispose);
        Assert.Contains("_cts?.Cancel();", dispose);
    }

    [Fact]
    public void ThePage_ReadsEverythingInTheAccountsScope_AndNeverATestRecord()
    {
        string code = PageSource();
        code = code[code.IndexOf("@code {", StringComparison.Ordinal)..];

        Assert.Single(Regex.Matches(code, @"new GetLiveBoardQuery\(_ctx\.Scope\)"));
        Assert.Single(Regex.Matches(code, @"new GetRecentAlertsQuery\(OpenAlertCounter\.Window, _ctx\.Scope\)"));
        Assert.Single(Regex.Matches(code, @"new GetUnknownReviewQueueQuery\(_ctx\.Scope\)"));
        Assert.Single(Regex.Matches(code, @"new GetVisitorsQuery\(_ctx\.Scope\)"));
        Assert.Single(Regex.Matches(code, @"new GetActivityFeedQuery\(LiveView\.FeedReadCount, LiveView\.FeedReadCount, _ctx\.Scope\)"));
        Assert.Contains("MonitoringStatusPolicy.Read(Database, DateTime.UtcNow, _ctx.Scope, snapshot: HealthWatch.Current)", code);
        Assert.Contains("snapshot.VisibleTo(_ctx?.Scope)", code);
        Assert.DoesNotContain("IncludeSimulated", code);

        // The open-alert number is the shared counter's: same window, same rule.
        Assert.Contains("OpenAlertCounter.CountOpen(_alerts.Select(item => item.Alert))", code);

        // A failed reload keeps what was loaded and says so.
        string failure = code[code.IndexOf("Live: the page could not be loaded.", StringComparison.Ordinal)..];
        failure = failure[..failure.IndexOf("private void Rebuild()", StringComparison.Ordinal)];
        Assert.Contains("_loadFailed = true;", failure);
        Assert.DoesNotContain("_board", failure);
        Assert.DoesNotContain("_loaded = false", failure);
    }

    [Fact]
    public void ThePage_IsBuiltFromTheSharedComponents_WithItsOwnGuardedClassNames()
    {
        string page = PageSource();

        foreach (string component in new[] { "PageHeader", "Panel", "EmptyState", "StatusBadge", "EvidencePicture" })
            Assert.Contains("<" + component + " ", page);

        foreach (string name in Ui4PageHost.ClassNames(page))
        {
            Assert.True(Regex.IsMatch(name, "^(lv|is)-[a-z0-9-]+$") || name == "ui1-sr-only", $"class \"{name}\"");
            foreach (string word in UiClassNameRules.RepaintedWords)
                Assert.False(name.Contains(word, StringComparison.Ordinal), $"\"{name}\" contains \"{word}\"");
        }

        Assert.DoesNotContain("<style", page);                              // styles live in Live.razor.css
        Assert.DoesNotContain("<img", page);                                // pictures go through EvidencePicture
        Assert.DoesNotContain("<video", page);                              // no live video (brief, section 3)
        Assert.DoesNotContain("target=\"_blank\"", page);
        Assert.DoesNotMatch(@"<p[\s>]", page);                              // the older sheets grey every <p>
        Assert.DoesNotContain("<table", page);
        Assert.Equal(Ui4PageHost.Count(page, "<svg "), Regex.Matches(page, @"<svg [^>]*aria-hidden=""true""").Count);
        Assert.DoesNotContain(page, c => c > 0x2000);                       // no emoji
    }

    [Fact]
    public void TheSheet_UsesTokensOnly_HasARuleForEveryClass_AndNoSmallText()
    {
        string sheet = Regex.Replace(SheetSource(), @"/\*.*?\*/", "", RegexOptions.Singleline);

        Assert.DoesNotMatch(@"#[0-9a-fA-F]{3,8}\b", sheet);
        Assert.DoesNotMatch(@"\b(rgb|rgba|hsl|hsla)\(", sheet);
        Assert.DoesNotContain("!important", sheet);
        Assert.DoesNotContain("outline: none", sheet);
        Assert.DoesNotContain("@keyframes", sheet);
        Assert.DoesNotContain("url(", sheet);

        foreach (string name in Ui4PageHost.ClassNames(PageSource()).Where(name => name.StartsWith("lv-", StringComparison.Ordinal)))
            Assert.True(sheet.Contains("." + name, StringComparison.Ordinal), $"no rule for .{name}");

        foreach (Match size in Regex.Matches(sheet, @"font-size:\s*(\d+)px"))
            Assert.True(int.Parse(size.Groups[1].Value) >= 12, $"font-size {size.Groups[1].Value}px is below 12px");

        // UI-T: click heights are the shell's tokens (a button 36 px, an action at the end of a line 28 px).
        // The shared picture's "wide" size is fixed; the tile's rule must beat it to fill the tile.
        Assert.Matches(@"\.lv-cam ::deep \.uic-pic\.is-wide \{[^}]*width: 100%;", sheet);
        Assert.Matches(@"\.lv-page \.lv-go \{[^}]*min-height: var\(--ui-control-small\);", sheet);
        Assert.Matches(@"\.lv-page \.lv-btn \{[^}]*min-height: var\(--ui-control\);", sheet);
    }

    [Fact]
    public void ThePage_SaysEveryState_InWords()
    {
        string page = PageSource();

        Assert.Contains("LiveView.LoadingLine", page);                      // loading
        Assert.Contains("NeedsAttention.AllClearTitle", page);              // empty, part by part
        Assert.Contains("LiveView.NoCamerasTitle", page);
        Assert.Contains("LiveView.FeedEmptyTitle", page);
        Assert.Contains("LiveView.LoadFailedLine", page);                   // error, with a way out
        Assert.Contains(">Retry</button>", page);
        Assert.Contains("CameraTiles.NoPictureLine", page);                 // no picture, or one that expired
        Assert.Contains("LiveView.NoCamerasScopedLine", page);              // nothing in this account's scope

        Assert.Equal("All clear.", NeedsAttention.AllClearTitle);
        Assert.Equal("Nothing needs attention right now.", NeedsAttention.AllClearLine);
        Assert.Equal("Entries and exits appear here when a door terminal or card reader is connected.", LiveView.EntriesLine);
        Assert.Equal("Tell your supervisor", LiveView.TellSupervisor);
        Assert.Equal("See all activity", LiveView.SeeAllActivity);
    }

    // ====================================================================
    // LiveView (pure)
    // ====================================================================

    private static AttentionItem Item(AttentionKind kind, AlertSeverity severity = AlertSeverity.High) =>
        new(kind, severity, "x", "x", "x", kind == AttentionKind.Alert ? 7 : null);

    [Theory]
    [InlineData(AccessControl.Admin, AttentionKind.Alert, "Open alert", "/alerts")]
    [InlineData(AccessControl.Operator, AttentionKind.Alert, "Open alert", "/alerts")]
    [InlineData(AccessControl.Viewer, AttentionKind.Alert, "Tell your supervisor", null)]
    [InlineData(AccessControl.Admin, AttentionKind.Camera, "Open cameras", "/cameras")]
    [InlineData(AccessControl.Operator, AttentionKind.Camera, "Tell your supervisor", null)]
    [InlineData(AccessControl.Viewer, AttentionKind.Camera, "Tell your supervisor", null)]
    [InlineData(AccessControl.Admin, AttentionKind.Service, "Open system health", "/system-health")]
    [InlineData(AccessControl.Operator, AttentionKind.Service, "Tell your supervisor", null)]
    public void EachLine_HasOneAction_ThatTheRoleCanUse(string role, AttentionKind kind, string label, string? href)
    {
        var action = LiveView.ActionOf(Item(kind), role);

        Assert.Equal(label, action.Label);
        Assert.Equal(href, action.Href);
        if (href != null)
            Assert.True(CampusGuard.Web.Navigation.NavigationModel.CanOpen(href, role));
    }

    [Fact]
    public void Colours_KeepOneMeaning()
    {
        // Owner's rule: offline red, not responding amber.
        Assert.Equal(Tone.Danger, LiveView.ToneOf(CameraTileState.Offline));
        Assert.Equal(Tone.Warning, LiveView.ToneOf(CameraTileState.NotResponding));
        Assert.Equal(Tone.Success, LiveView.ToneOf(CameraTileState.Online));
        Assert.Equal(Tone.Device, LiveView.ToneOf(CameraTileState.Unknown));

        // A device that is down is red like its tile; an alert keeps the Alerts page's colour.
        Assert.Equal(Tone.Danger, LiveView.ToneOf(Item(AttentionKind.Camera)));
        Assert.Equal(Tone.Danger, LiveView.ToneOf(Item(AttentionKind.Service, AlertSeverity.Critical)));
        foreach (var severity in Enum.GetValues<AlertSeverity>())
            Assert.Equal(AlertsView.ToneOf(severity), LiveView.ToneOf(Item(AttentionKind.Alert, severity)));
    }

    [Fact]
    public void TheFiveNumbers_AreInOrder_AndLinkOnlyWhereTheRoleMayGo()
    {
        var today = new TodayNumbersDto(KnownPeople: 14, WatchlistMatches: 1, PlateReads: 1240, AccessRecords: 0, Entries: 0, Exits: 0);

        var admin = LiveView.Numbers(today, unknownToReview: 5, openAlerts: 3, visitorsInside: 2, AccessControl.Admin);

        Assert.Equal(
            ["Known people seen", "Unknown faces to review", "Open alerts", "Vehicles seen", "Visitors inside now"],
            admin.Select(number => number.Label));
        Assert.Equal(["14", "5", "3", "1,240", "2"], admin.Select(number => number.Value));
        Assert.Equal("each person counted once", admin[0].Line);
        Assert.Equal("plate reads", admin[3].Line);
        Assert.Equal([null, "/unknowns", "/alerts", null, "/visitors"], admin.Select(number => number.Href));

        // A Viewer sees the number, without a link to a page it may not open.
        var viewer = LiveView.Numbers(today, 5, 3, 2, AccessControl.Viewer);
        Assert.Equal("3", viewer.Single(number => number.Key == LiveView.AlertsKey).Value);
        Assert.Null(viewer.Single(number => number.Key == LiveView.AlertsKey).Href);
        Assert.Equal("/unknowns", viewer.Single(number => number.Key == LiveView.UnknownKey).Href);
    }

    [Fact]
    public void EntriesAndExits_AreShownOnlyWhenAccessRecordsExistToday()
    {
        Assert.Equal(LiveView.EntriesLine, LiveView.EntriesAndExits(TodayNumbersDto.Empty));
        Assert.Equal(LiveView.EntriesLine, LiveView.EntriesAndExits(new TodayNumbersDto(9, 0, 4, 0, 0, 0)));
        Assert.Equal("Entries today: 12. Exits today: 7.", LiveView.EntriesAndExits(new TodayNumbersDto(9, 0, 4, 20, 12, 7)));
    }

    private static ActivityRecordDto Record(string key, int minute, ActivityPanelKind panel = ActivityPanelKind.Observations) => new(
        key, int.Parse(key[1..]), new DateTime(2026, 12, 9, 10, 0, 0, DateTimeKind.Local).AddMinutes(minute), panel,
        ActivityDeviceKind.Camera, "Gate A", "Gate A", ActivitySubjectKind.Person, "Amna Riaz", 7, "REG-1", "Student",
        "Entry", "Grant", "Normal", ActivityOutcome.Recognised, null, null, false, false, false, null);

    [Fact]
    public void TheFeed_IsBothPanelsMerged_NewestFirst_CutToEight()
    {
        var observations = Enumerable.Range(1, 10).Select(i => Record("F" + i, minute: i * 2)).ToList();           // even minutes
        var access = Enumerable.Range(11, 10).Select(i => Record("F" + i, minute: (i - 10) * 2 + 1, ActivityPanelKind.Access)).ToList();

        var feed = LiveView.Feed(observations, access);

        Assert.Equal(LiveView.FeedCount, feed.Count);
        Assert.Equal(8, feed.Count);
        Assert.Equal(["F20", "F10", "F19", "F9", "F18", "F8", "F17", "F7"], feed.Select(record => record.Key));
        Assert.Equal(feed.OrderByDescending(record => record.TimestampLocal).Select(record => record.Key), feed.Select(record => record.Key));

        // The same record in both lists is shown once; fewer than eight is fewer than eight.
        Assert.Equal(["F2", "F1"], LiveView.Feed([Record("F1", 1), Record("F2", 2)], [Record("F1", 1)]).Select(record => record.Key));
        Assert.Empty(LiveView.Feed([], []));
        Assert.True(LiveView.FeedReadCount >= LiveView.FeedCount);
        Assert.Equal(LiveView.FeedReadCount, GetActivityFeedQuery.ClampCount(LiveView.FeedReadCount));
    }

    [Fact]
    public void TheFooterLine_HasOnlyFactsTheHealthSourceHas()
    {
        var fine = new HealthVerdict(HealthLevel.Healthy, "Healthy", "");

        Assert.Empty(LiveView.HealthFacts(null, workerConnected: true, 10));
        Assert.Equal(["Database: not available"], LiveView.HealthFacts(ServiceHealthDto.DatabaseDown, true, 10));

        // No delivery was ever recorded: no word about alert emails. UI-4b: the Worker reports
        // but recognition never did, so the state is not known (it said "running" before).
        Assert.Equal(
            ["Recognition service: state not known", "Database: available", "Updates: live"],
            LiveView.HealthFacts(new ServiceHealthDto(true, fine, null, null), workerConnected: true, 10));

        Assert.Equal(
            ["Recognition service: not running", "Database: available", "Alert emails: working", "Updates: every 15 seconds"],
            LiveView.HealthFacts(
                new ServiceHealthDto(true, new HealthVerdict(HealthLevel.Critical, "Stale", ""), null, new NotificationHealthSummary(2, 0, 2, 0, 0, 0)),
                workerConnected: false, 15));

        // Nothing the system cannot tell: no storage, backup or skipped-frame figure.
        string all = string.Join(" ", LiveView.HealthFacts(new ServiceHealthDto(true, fine, fine, new NotificationHealthSummary(2, 0, 2, 0, 0, 0)), true, 10));
        foreach (string word in new[] { "Storage", "backup", "skipped", "%" })
            Assert.DoesNotContain(word, all, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TheCameraSummary_CountsEachState()
    {
        static CameraTile Tile(int id, CameraTileState state) =>
            new(new CameraFactsDto(id, "Cam " + id, "Cam " + id, "Face", null, 0, null), state, null);

        Assert.Equal("", LiveView.CameraSummary([]));
        Assert.Equal("1 camera: 1 online", LiveView.CameraSummary([Tile(1, CameraTileState.Online)]));
        Assert.Equal("4 cameras: 1 offline, 1 not responding, 2 online", LiveView.CameraSummary(
            [Tile(1, CameraTileState.Offline), Tile(2, CameraTileState.NotResponding), Tile(3, CameraTileState.Online), Tile(4, CameraTileState.Online)]));
    }

    // ====================================================================
    // The page, rendered
    // ====================================================================

    [Theory]
    [InlineData(AccessControl.Admin)]
    [InlineData(AccessControl.Operator)]
    [InlineData(AccessControl.Viewer)]
    public async Task AnEmptySystem_SaysSoInEveryPart_ForEveryRole(string role)
    {
        using var t = new Ui4PageHost(role);

        string html = await t.RenderAsync<Live>();

        Assert.Contains(">Live</h1>", html);
        Assert.Contains("What needs attention now, and what the cameras see.", html);
        Assert.Contains("All clear.", html);
        Assert.Contains("Nothing needs attention right now.", html);
        Assert.Contains("No cameras to show.", html);
        Assert.Contains("Nothing seen yet today.", html);
        Assert.Contains("Entries and exits appear here when a door terminal or card reader is connected.", html);
        Assert.Contains("See all activity", html);
        Assert.Contains("href=\"/activity\"", html);
        Assert.Contains("Database: available", html);

        // Five numbers, all zero; nothing is made up.
        Assert.Equal(5, Ui4PageHost.Count(html, "class=\"lv-num\""));
        Assert.Equal(5, Regex.Matches(html, @"<span class=""lv-num-value""[^>]*>0</span>").Count);
        Assert.DoesNotContain("class=\"lv-need ", html);
        Assert.DoesNotContain("lv-cam\"", html);
        Assert.DoesNotContain("lv-row", html);
        Assert.DoesNotContain("could not be loaded", html);
        Assert.DoesNotContain("<video", html);
    }

    [Theory]
    [InlineData(AccessControl.Admin)]
    [InlineData(AccessControl.Operator)]
    public async Task TheOpenAlertNumber_IsTheSharedCountersNumber(string role)
    {
        using var t = new Ui4PageHost(role);
        t.Camera(GateA);
        int rashid = t.Person("Rashid Saleem");
        t.Alert(GateA, $"Blacklist face detected: Rashid Saleem at {GateA}.", "Critical", t.Sighting(GateA, rashid, category: PersonCategory.Blacklist));
        t.Alert(GateA, $"Blacklist face detected: Rashid Saleem at {GateA}.", "Critical", t.Sighting(GateA, rashid, 1, category: PersonCategory.Blacklist));
        int done = t.Alert(GateA, $"Blacklist face detected: Rashid Saleem at {GateA}.", "Critical", t.Sighting(GateA, rashid, 2, category: PersonCategory.Blacklist));
        Assert.True(t.Db.AcknowledgeAlert(done));

        string html = await t.RenderAsync<Live>();
        await t.OpenAlerts.RefreshAsync();

        // Sidebar badge and bell (OpenAlertCounter), the Alerts page's rule (AlertBoard) and Live: one number.
        Assert.Equal(2, t.OpenAlerts.Count);
        var alerts = await t.Mediator.Send(new GetRecentAlertsQuery(OpenAlertCounter.Window, UserScope.Unscoped));
        Assert.Equal(2, AlertBoard.OpenCount(AlertBoard.Read(alerts)));
        Assert.Matches(@"<span class=""lv-num-value""[^>]*>2</span>\s*<span class=""lv-num-label""[^>]*>Open alerts</span>", html);
        Assert.Contains("href=\"/alerts\"", html);

        // And the two open ones are what needs attention; the acknowledged one is not.
        // WATCH-1: both are watchlist alerts: red lines.
        Assert.Equal(2, Ui4PageHost.Count(html, "class=\"lv-need is-watchlist\""));
        Assert.Contains("Watchlist match: Rashid Saleem", html);
        Assert.Contains(">Open alert</a>", html);
    }

    [Fact]
    public async Task AViewer_SeesTheSameAlerts_ButIsToldWhomToTell()
    {
        using var t = new Ui4PageHost(AccessControl.Viewer);
        t.Camera(GateA);
        t.Alert(GateA, $"Blacklist face detected: Rashid Saleem at {GateA}.", "Critical", t.Sighting(GateA, t.Person("Rashid Saleem"), category: PersonCategory.Blacklist));
        t.Banner.CameraOffline(GateA, minutesAgo: 12);

        string html = await t.RenderAsync<Live>();

        Assert.Equal(2, Ui4PageHost.Count(html, "class=\"lv-need "));
        Assert.Equal(1, Ui4PageHost.Count(html, "class=\"lv-need is-watchlist\""));     // WATCH-1: the watchlist alert, first
        Assert.Equal(2, Ui4PageHost.Count(html, ">Tell your supervisor</span>"));
        Assert.DoesNotContain("href=\"/alerts\"", html);
        Assert.DoesNotContain("href=\"/cameras\"", html);
        Assert.Matches(@"<span class=""lv-num-value""[^>]*>1</span>\s*<span class=""lv-num-label""[^>]*>Open alerts</span>", html);

        // The shared counter gives a Viewer no number (no Alerts page), so the shell shows none.
        await t.OpenAlerts.RefreshAsync();
        Assert.Null(t.OpenAlerts.Count);
    }

    [Fact]
    public async Task AnOfflineCamera_ComesFirst_SaysSinceWhen_AndNeedsAttention()
    {
        using var t = new Ui4PageHost(AccessControl.Admin);
        t.Camera(GateA);
        t.Camera(GateB);
        t.Camera("Old yard", enabled: false);
        t.CameraHealth(GateA);
        t.CameraHealth(GateB, frameAgeSeconds: 900);
        t.Banner.CameraOffline(GateB, minutesAgo: 15);
        t.Sighting(GateA, t.Person("Amna Riaz"), snapshot: "match_amna.jpg");

        string html = await t.RenderAsync<Live>();

        string since = DateTime.Now.AddMinutes(-15).ToString("HH:mm");
        Assert.Equal(2, Ui4PageHost.Count(html, "class=\"lv-cam\""));               // the camera that is turned off has no tile
        Assert.DoesNotContain("Old yard", html);
        Assert.True(html.IndexOf("Offline since", StringComparison.Ordinal) < html.IndexOf(">Online<", StringComparison.Ordinal));
        Assert.Matches("Offline since " + Regex.Escape(since[..3]) + @"\d\d", html);
        Assert.Contains("2 cameras: 1 offline, 1 online", html);

        // The stored name's bracket part is never shown.
        Assert.Contains("Gate B is offline", html);
        Assert.DoesNotContain("[Group:", html);
        // UI-PLAN P4b: the line opens that camera ("Open camera").
        Assert.Matches(@"href=""/cameras\?cameraId=\d+""[^>]*>Open camera</a>", html);

        // A tile shows the newest picture through the evidence route, or says there is none.
        Assert.Contains("src=\"/snapshots/match_amna.jpg\"", html);
        Assert.Contains("1 sighting today", html);
        Assert.Contains("Newest picture ", html);
        // The tile without a picture says so once (in the picture's place), not a second time under it.
        Assert.Equal(1, Ui4PageHost.Count(html, "No picture yet today"));
        Assert.Contains("No sightings today", html);
    }

    [Fact]
    public async Task AScopedOperator_SeesOnlyItsOwnCamerasRecordsAndCounts()
    {
        using var t = new Ui4PageHost(AccessControl.Operator, new UserScope(false, [GateA], [], "ui4.operator"));
        t.Camera(GateA);
        t.Camera(GateB);
        int amna = t.Person("Amna Riaz");
        int bilal = t.Person("Bilal Khan");
        t.Sighting(GateA, amna, minute: 1);
        t.Sighting(GateB, bilal, minute: 2);
        t.Sighting(GateB, t.Person("Dua Shah"), minute: 3);
        t.Plate(GateA, "LEB 1234", minute: 4);
        t.Plate(GateB, "XYZ 999", minute: 5);
        t.Unknown(GateA);
        t.Unknown(GateB);
        t.Unknown(GateB);
        t.Alert(GateA, $"Blacklist face detected: Amna Riaz at {GateA}.", "Critical", t.Sighting(GateA, amna, 6, category: PersonCategory.Blacklist));
        t.Alert(GateB, $"Blacklist face detected: Bilal Khan at Gate B.", "Critical", t.Sighting(GateB, bilal, 7, category: PersonCategory.Blacklist));
        t.Banner.CameraOffline(GateB, minutesAgo: 20);

        string html = await t.RenderAsync<Live>();

        // Cameras: Gate A only. The offline camera of another control room is not this account's business.
        Assert.Equal(1, Ui4PageHost.Count(html, "class=\"lv-cam\""));
        Assert.DoesNotContain("Gate B", html);
        Assert.DoesNotContain("Bilal Khan", html);
        Assert.DoesNotContain("Dua Shah", html);
        Assert.DoesNotContain("XYZ 999", html);

        // Counts: one known person, one unknown face, one open alert, one plate read.
        Assert.Equal(["1", "1", "1", "1", "0"], Regex.Matches(html, @"<span class=""lv-num-value""[^>]*>([^<]*)</span>").Select(m => m.Groups[1].Value));
        Assert.Equal(1, Ui4PageHost.Count(html, "class=\"lv-need is-watchlist\""));
        Assert.Contains("Watchlist match: Amna Riaz", html);

        // Feed: Gate A's records only.
        Assert.Contains("Amna Riaz", html);
        Assert.Contains("LEB 1234", html);
        Assert.Equal(3, Ui4PageHost.Count(html, "class=\"lv-row "));

        // Every read carried the account's scope: nothing unscoped was asked.
        await t.OpenAlerts.RefreshAsync();
        Assert.Equal(1, t.OpenAlerts.Count);
    }

    [Fact]
    public async Task TheFeed_ShowsTheNewestEight_WithoutTestRecords()
    {
        using var t = new Ui4PageHost(AccessControl.Admin);
        t.Camera(GateA);
        int amna = t.Person("Amna Riaz");
        for (int i = 0; i < 7; i++)
            t.Sighting(GateA, amna, minute: i);
        for (int i = 0; i < 4; i++)
            t.Plate(GateA, "LEB 100" + i, minute: 10 + i);
        t.Sighting(GateA, t.Person("Test Person"), minute: 30, simulated: true);
        t.Visitor("Guest One", VisitorWorkflow.CheckedIn);
        t.Visitor("Guest Two", VisitorWorkflow.CheckedIn);
        t.Visitor("Guest Three", "Expected");

        string html = await t.RenderAsync<Live>();

        Assert.Equal(8, Ui4PageHost.Count(html, "class=\"lv-row "));
        Assert.DoesNotContain("Test Person", html);
        Assert.True(html.IndexOf("LEB 1003", StringComparison.Ordinal) < html.IndexOf("LEB 1000", StringComparison.Ordinal));
        Assert.Matches(@"<span class=""lv-num-value""[^>]*>1</span>\s*<span class=""lv-num-label""[^>]*>Known people seen</span>", html);
        Assert.Matches(@"<span class=""lv-num-value""[^>]*>4</span>\s*<span class=""lv-num-label""[^>]*>Vehicles seen</span>", html);
        Assert.Matches(@"<span class=""lv-num-value""[^>]*>2</span>\s*<span class=""lv-num-label""[^>]*>Visitors inside now</span>", html);
        Assert.Contains("href=\"/visitors\"", html);
    }

    [Fact]
    public async Task WhenTheFirstLoadFails_ThePageSaysSo_AndOffersRetry()
    {
        using var t = new Ui4PageHost(AccessControl.Operator);
        t.Mediator.Fail = typeof(GetLiveBoardQuery);

        string html = await t.RenderAsync<Live>();

        Assert.Contains("role=\"alert\"", html);
        Assert.Contains(LiveView.LoadFailedLine, html);
        Assert.Contains(">Retry</button>", html);
        Assert.DoesNotContain("All clear.", html);                          // nothing is claimed that was not read
        Assert.DoesNotContain("The database is not available.", html);      // no exception text on the page
    }
}
