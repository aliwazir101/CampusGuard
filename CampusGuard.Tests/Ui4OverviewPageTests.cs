using System.Text.RegularExpressions;
using CampusGuard.Core.Application.Activity;
using CampusGuard.Core.Application.Alerts;
using CampusGuard.Core.Application.Audit;
using CampusGuard.Core.Application.Audit.Queries;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Dashboard;
using CampusGuard.Core.Application.Incidents;
using CampusGuard.Core.Application.SystemHealth;
using CampusGuard.Core.Application.Users;
using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Web.Components.Pages;
using CampusGuard.Web.Components.UI;
using CampusGuard.Web.Navigation;
using CampusGuard.Web.Services;

namespace CampusGuard.Tests;

/// <summary>
/// UI-4 step 3: the Overview page (the Administrator's first page). Source
/// contracts, the words and links of OverviewView, and the page rendered
/// against a temporary database.
/// </summary>
public class Ui4OverviewPageTests
{
    private const string GateA = Ui4PageHost.GateA;
    private const string GateB = Ui4PageHost.GateB;
    private const string Address = "http://localhost/";

    private static readonly DateTime NowLocal = new(2026, 12, 9, 14, 30, 0, DateTimeKind.Local);

    private static string PageSource() => Ui4PageHost.Source("CampusGuard.Web", "Components", "Pages", "Overview.razor");
    private static string SheetSource() => Ui4PageHost.Source("CampusGuard.Web", "Components", "Pages", "Overview.razor.css");

    // ====================================================================
    // Source contracts
    // ====================================================================

    [Fact]
    public void ThePage_IsTheFirstPage_ForAnAdministratorOnly()
    {
        string page = PageSource();

        Assert.Contains("@page \"/\"", page);
        Assert.Contains("@rendermode InteractiveServer", page);
        Assert.Contains("@attribute [Microsoft.AspNetCore.Authorization.Authorize(Roles = \"Admin\")]", page);
        Assert.Equal("Overview", OverviewView.Title);
        Assert.Equal("What needs fixing today, and how the system is doing.", OverviewView.Purpose);
        Assert.Contains("<PageHeader Title=\"@OverviewView.Title\" Purpose=\"@OverviewView.Purpose\">", page);

        // The role as the database holds it now decides, not the cookie: nothing is drawn
        // and nothing is read for anyone else, who is taken to Live.
        Assert.Contains("@if (_ctx?.IsAdmin == true)", page);
        string open = page[page.IndexOf("protected override async Task OnInitializedAsync()", StringComparison.Ordinal)..];
        open = open[..open.IndexOf("protected override void OnAfterRender", StringComparison.Ordinal)];
        Assert.True(
            open.IndexOf("if (!_ctx.IsAdmin)", StringComparison.Ordinal) < open.IndexOf("await LoadAsync(", StringComparison.Ordinal));
        Assert.Contains("Navigation.NavigateTo(NavigationModel.LiveRoute, replace: true);", open);

        // The old page's file is gone: one page answers "/".
        string pages = Path.GetDirectoryName(Path.Combine(
            Ui4PageHost.Root(), "CampusGuard.Web", "Components", "Pages", "Overview.razor"))!;
        Assert.False(File.Exists(Path.Combine(pages, "Home.razor")));
        Assert.Single(Directory.GetFiles(pages, "*.razor", SearchOption.AllDirectories),
            file => Regex.IsMatch(File.ReadAllText(file), @"^@page ""/""\s*$", RegexOptions.Multiline));
    }

    [Fact]
    public void ThePage_ReadsRealCounts_InTheAccountsScope()
    {
        string page = PageSource();
        string markup = page[..page.IndexOf("@code {", StringComparison.Ordinal)];
        string code = page[page.IndexOf("@code {", StringComparison.Ordinal)..];

        Assert.Single(Regex.Matches(code, @"new GetLiveBoardQuery\(_ctx\.Scope\)"));
        Assert.Single(Regex.Matches(code, @"new GetRecentAlertsQuery\(OpenAlertCounter\.Window, _ctx\.Scope\)"));
        Assert.Single(Regex.Matches(code, @"new GetUnknownReviewQueueQuery\(_ctx\.Scope\)"));
        Assert.Single(Regex.Matches(code, @"new GetIncidentsQuery\(500, _ctx\.Scope\)"));
        Assert.Single(Regex.Matches(code, @"new GetServiceHealthQuery\(\)"));
        Assert.Single(Regex.Matches(code, @"new GetAuditEntriesQuery\(OverviewView\.AuditReadCount\)"));
        Assert.Single(Regex.Matches(code, @"new GetPeopleWithoutCameraPhotoQuery\(_ctx\.Scope\)"));
        // UI-T: the table of recent activity is the Live page's own feed read, in the same scope.
        Assert.Single(Regex.Matches(code, @"new GetActivityFeedQuery\(LiveView\.FeedReadCount, LiveView\.FeedReadCount, _ctx\.Scope\)"));
        Assert.Contains("_feed = LiveView.Feed(feed.Observations, feed.Access);", code);

        // The open-alert line is the shared counter's number; devices are the banner's own list.
        Assert.Contains("OpenAlertCounter.CountOpen(_alerts.Select(item => item.Alert))", code);
        Assert.Contains("snapshot.VisibleTo(_ctx?.Scope)", code);
        Assert.Contains("HealthCards.Build(_health, tiles, _board.CamerasTurnedOff, _now)", code);
        Assert.Contains("StaffChanges.Newest(", code);

        // Nothing is read while rendering.
        Assert.DoesNotContain("Mediator.Send", markup);
        Assert.DoesNotContain("HealthWatch.Current", markup);

        // "People without a camera photo" reads every person's photos: on open and on Refresh, never by the timer.
        Assert.Contains("if (countPeople)", code);
        Assert.Contains("await LoadAsync(countPeople: false);", code[code.IndexOf("private async Task ReloadLoopAsync", StringComparison.Ordinal)..]);
        Assert.Contains("private Task RefreshAsync() => LoadAsync(countPeople: true);", code);

        // A reload never faster than every 10 seconds; leaving the page ends it.
        Assert.Contains("_reloadSeconds = Math.Max(Settings.Value.RefreshSeconds, 10);", code);
        Assert.Single(Regex.Matches(code, @"new PeriodicTimer\("));
        string dispose = code[code.IndexOf("public void Dispose()", StringComparison.Ordinal)..];
        Assert.Contains("HealthWatch.Changed -= OnHealthChanged;", dispose);
        Assert.Contains("_cts?.Cancel();", dispose);

        // A failed reload keeps what was loaded and says so.
        string failure = code[code.IndexOf("Overview: the page could not be loaded.", StringComparison.Ordinal)..];
        failure = failure[..failure.IndexOf("private void Rebuild()", StringComparison.Ordinal)];
        Assert.Contains("_loadFailed = true;", failure);
        Assert.DoesNotContain("_loaded = false", failure);
    }

    [Fact]
    public void ThePage_IsBuiltFromTheSharedComponents_WithItsOwnGuardedClassNames()
    {
        string page = PageSource();

        foreach (string component in new[] { "PageHeader", "Panel", "EmptyState", "StatusBadge" })
            Assert.Contains("<" + component + " ", page);

        foreach (string name in Ui4PageHost.ClassNames(page))
        {
            Assert.True(Regex.IsMatch(name, "^(ov|is)-[a-z0-9-]+$"), $"class \"{name}\"");
            foreach (string word in UiClassNameRules.RepaintedWords)
                Assert.False(name.Contains(word, StringComparison.Ordinal), $"\"{name}\" contains \"{word}\"");
        }

        Assert.DoesNotContain("<style", page);
        Assert.DoesNotContain("<img", page);
        // UI-T: the dense table is made of ARIA table roles, not of table elements
        // (the older sheets repaint every th and td), in its own scroll box.
        Assert.DoesNotContain("<table", page);
        Assert.Contains("<div class=\"ov-rows\" role=\"table\">", page);
        Assert.Equal(6, Ui4PageHost.Count(page, "role=\"columnheader\""));
        Assert.Equal(6, Ui4PageHost.Count(page, "role=\"cell\""));
        Assert.Contains("<div class=\"ov-feed\" tabindex=\"0\" role=\"group\"", page);
        Assert.DoesNotContain("target=\"_blank\"", page);
        Assert.DoesNotMatch(@"<p[\s>]", page);                              // the older sheets grey every <p>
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

        foreach (string name in Ui4PageHost.ClassNames(PageSource()).Where(name => name.StartsWith("ov-", StringComparison.Ordinal)))
            Assert.True(sheet.Contains("." + name, StringComparison.Ordinal), $"no rule for .{name}");

        foreach (Match size in Regex.Matches(sheet, @"font-size:\s*(\d+)px"))
            Assert.True(int.Parse(size.Groups[1].Value) >= 12, $"font-size {size.Groups[1].Value}px is below 12px");

        // UI-T: a button and a link keep a guaranteed click height. The heights are the
        // shell's density tokens now (36 px for a button, 28 px inside a row or a card's edge).
        Assert.Matches(@"\.ov-page \.ov-go \{[^}]*min-height: var\(--ui-control-small\);", sheet);
        Assert.Matches(@"\.ov-page \.ov-btn \{[^}]*min-height: var\(--ui-control\);", sheet);
        string shell = Ui4PageHost.Source("CampusGuard.Web", "wwwroot", "css", "campusguard-ui1-shell.css");
        Assert.Contains("--ui-control: 36px;", shell);
        Assert.Contains("--ui-control-small: 28px;", shell);
        Assert.Contains("--ui-row: 36px;", shell);
        Assert.Contains("overflow-x: auto;", sheet);                        // the table's own scroll box
        Assert.Contains("outline: 3px solid var(--ui-focus);", sheet);
    }

    // ====================================================================
    // OverviewView (pure)
    // ====================================================================

    private static HealthBannerItem Camera(string name) =>
        new(HealthBannerSeverity.Critical, HealthEpisodeKind.CameraOffline, name, $"Camera {name} offline", "", DateTime.UtcNow);

    private static HealthBannerItem Worker() =>
        new(HealthBannerSeverity.Critical, HealthEpisodeKind.WorkerStale, "", "The Vision Worker is not running", "", DateTime.UtcNow);

    [Theory]
    [InlineData(TodoKind.DeviceDown, "Open cameras", "/cameras")]
    [InlineData(TodoKind.OpenAlerts, "Open alerts", "/alerts")]
    [InlineData(TodoKind.UnknownFaces, "Review", "/unknowns")]
    [InlineData(TodoKind.UnownedIncidents, "Open incidents", "/incidents")]
    [InlineData(TodoKind.NoCameraPhoto, "Open people", "/persons")]
    public void EachToDoLine_HasOneAction_OnAPageAnAdministratorMayOpen(TodoKind kind, string label, string href)
    {
        var action = OverviewView.ActionOf(new TodoItem(kind, "x", "x"), [Camera(GateA)]);

        Assert.Equal(label, action.Label);
        Assert.Equal(href, action.Href);
        Assert.True(NavigationModel.CanOpen(href, AccessControl.Admin));
    }

    [Fact]
    public void WhenOnlyTheVisionWorkerIsDown_TheActionIsSystemHealth()
    {
        var device = new TodoItem(TodoKind.DeviceDown, "x", "x");

        Assert.Equal("/system-health", OverviewView.ActionOf(device, [Worker()]).Href);
        Assert.Equal("/cameras", OverviewView.ActionOf(device, [Worker(), Camera(GateA)]).Href);
        Assert.Equal("/cameras", OverviewView.ActionOf(device, []).Href);
        Assert.True(NavigationModel.CanOpen("/system-health", AccessControl.Admin));
    }

    [Fact]
    public void Colours_KeepOneMeaning()
    {
        // Red is for what is down; what waits for a person is amber; a tip is blue.
        Assert.Equal(Tone.Danger, OverviewView.ToneOf(TodoKind.DeviceDown));
        Assert.Equal(Tone.Warning, OverviewView.ToneOf(TodoKind.OpenAlerts));
        Assert.Equal(Tone.Warning, OverviewView.ToneOf(TodoKind.UnknownFaces));
        Assert.Equal(Tone.Info, OverviewView.ToneOf(TodoKind.UnownedIncidents));
        Assert.Equal(Tone.Info, OverviewView.ToneOf(TodoKind.NoCameraPhoto));

        foreach (var level in Enum.GetValues<HealthLevel>())
            Assert.Equal(LiveView.ToneOf(level), OverviewView.ToneOf(level));
        Assert.Equal(
            ["OK", "Check", "Problem", "Not known"],
            new[] { HealthLevel.Healthy, HealthLevel.Warning, HealthLevel.Critical, HealthLevel.Unknown }.Select(OverviewView.LevelWord));
    }

    private static AlertDto Alert(int id, DateTime whenLocal, bool acknowledged) =>
        new(id, whenLocal.ToUniversalTime(), whenLocal, GateA, $"Blacklist face detected: Someone at {GateA}.", "Critical", acknowledged, null);

    [Fact]
    public void TheSixNumbers_AreLivesFour_ThenWatchlistSightings_ThenTodaysAlerts()
    {
        var today = new TodayNumbersDto(KnownPeople: 14, WatchlistMatches: 1, PlateReads: 1240, AccessRecords: 0, Entries: 0, Exits: 0);
        var alerts = AlertBoard.Read(
        [
            Alert(1, NowLocal.AddMinutes(-5), acknowledged: false),
            Alert(2, NowLocal.AddMinutes(-50), acknowledged: true),
            Alert(3, NowLocal.AddHours(-3), acknowledged: false),
            Alert(4, NowLocal.AddDays(-1), acknowledged: false),            // yesterday's: open, but not raised today
            Alert(5, NowLocal.AddDays(-2), acknowledged: true)
        ]);

        var numbers = OverviewView.Numbers(today, unknownToReview: 5, alerts, NowLocal, window: 100);

        Assert.Equal(
            ["Known people seen", "Unknown faces to review", "Open alerts", "Vehicles seen", "Watchlist sightings", "Alerts raised today"],
            numbers.Select(number => number.Label));
        Assert.Equal(["14", "5", "3", "1,240", "1", "3"], numbers.Select(number => number.Value));
        Assert.Equal("plate reads", numbers[3].Line);
        Assert.Equal("1 acknowledged, 2 open", numbers[5].Line);
        Assert.Equal([null, "/unknowns", "/alerts", null, null, "/alerts"], numbers.Select(number => number.Href));

        // The open number is the shared counter's rule.
        Assert.Equal(OpenAlertCounter.CountOpen(alerts.Select(item => item.Alert)).ToString(), numbers[2].Value);

        // The first four are the numbers Live shows, word for word.
        var live = LiveView.Numbers(today, 5, 3, 0, AccessControl.Admin);
        Assert.Equal(live.Take(4).Select(number => (number.Label, number.Value)), numbers.Take(4).Select(number => (number.Label, number.Value)));
    }

    [Fact]
    public void WhenTheAlertListIsFullOfTodaysAlerts_TheNumberSaysOrMore()
    {
        var full = AlertBoard.Read(Enumerable.Range(1, 3).Select(i => Alert(i, NowLocal.AddMinutes(-i), acknowledged: i == 1)));

        Assert.Equal("3 or more", OverviewView.Numbers(TodayNumbersDto.Empty, 0, full, NowLocal, window: 3)[5].Value);
        Assert.Equal("3", OverviewView.Numbers(TodayNumbersDto.Empty, 0, full, NowLocal, window: 100)[5].Value);
        Assert.Equal("0", OverviewView.Numbers(TodayNumbersDto.Empty, 0, [], NowLocal, window: 100)[5].Value);
        Assert.Equal("0 acknowledged, 0 open", OverviewView.Numbers(TodayNumbersDto.Empty, 0, [], NowLocal, window: 100)[5].Line);
    }

    [Fact]
    public void AChangesTime_IsTheClockToday_AndTheDateBefore()
    {
        static StaffChange At(DateTime when) => new(when, "admin", "enrolled ", "Sana Malik", "");

        Assert.Equal("11:42", OverviewView.TimeOf(At(new DateTime(2026, 12, 9, 11, 42, 0)), NowLocal));
        Assert.Equal("8 Dec 18:20", OverviewView.TimeOf(At(new DateTime(2026, 12, 8, 18, 20, 0)), NowLocal));
    }

    [Fact]
    public void TheLinks_AreExistingPages()
    {
        Assert.Equal("Add person", OverviewView.AddPerson);
        Assert.Equal("/persons?tab=gallery", OverviewView.AddPersonHref);       // the People page's own enrol form
        string people = Ui4PageHost.Source("CampusGuard.Web", "Components", "Pages", "Persons.razor");
        Assert.Contains("private const string ViewList = \"gallery\";", people);        // ?tab=gallery is the list (UI-PLAN P2)

        foreach (string route in new[] { "/persons", "/reports", "/audit", "/system-health" })
            Assert.True(NavigationModel.CanOpen(route, AccessControl.Admin), route);
        Assert.Equal(5, OverviewView.ChangesShown);
        Assert.Equal(OverviewView.AuditReadCount, new GetAuditEntriesQuery().Count);
    }

    // ====================================================================
    // The page, rendered
    // ====================================================================

    [Fact]
    public async Task AnEmptySystem_HasNothingToFix_AndSaysSo()
    {
        using var t = new Ui4PageHost(AccessControl.Admin, address: Address);

        string html = await t.RenderAsync<Overview>();

        Assert.Contains(">Overview</h1>", html);
        Assert.Contains("What needs fixing today, and how the system is doing.", html);
        Assert.Contains("Nothing to fix today.", html);
        Assert.Contains("No changes by staff yet.", html);
        Assert.DoesNotContain("class=\"ov-task\"", html);
        Assert.DoesNotContain("class=\"ov-change\"", html);

        // Six numbers, all zero; nothing is made up.
        Assert.Equal(6, Ui4PageHost.Count(html, "class=\"ov-num\""));
        Assert.Equal(6, Regex.Matches(html, @"<span class=""ov-num-value""[^>]*>0</span>").Count);
        Assert.Contains("Entries and exits appear here when a door terminal or card reader is connected.", html);

        // Health: no camera is registered and no alert was ever sent, so those two cards are left out.
        Assert.Contains(">Database</span>", html);
        Assert.Contains(">Available</span>", html);
        Assert.DoesNotContain(">Cameras</span>", html);
        Assert.DoesNotContain(">Alert delivery</span>", html);
        foreach (string made in new[] { "Storage", "backup", "% used", "frames skipped" })
            Assert.DoesNotContain(made, html, StringComparison.OrdinalIgnoreCase);

        // The page's links.
        Assert.Contains("href=\"/persons?tab=gallery\"", html);
        Assert.Contains("href=\"/reports\"", html);
        Assert.Contains("href=\"/audit\"", html);
        Assert.Contains("href=\"/system-health\"", html);
        Assert.Null(t.NavigatedTo);
    }

    [Fact]
    public async Task EveryToDoLine_ComesFromARealCount_AndLinksToItsPage()
    {
        using var t = new Ui4PageHost(AccessControl.Admin, address: Address);
        t.Camera(GateA);
        t.Camera(GateB);
        t.Camera("Old yard", enabled: false);
        t.CameraHealth(GateA);
        t.WorkerHeartbeat();
        t.Banner.CameraOffline(GateB, minutesAgo: 15);

        int rashid = t.Person("Rashid Saleem");
        int amna = t.Person("Amna Riaz");
        t.FacePhoto(rashid, fromCamera: true);
        t.FacePhoto(amna, fromCamera: false);                               // an uploaded photo only
        t.Alert(GateA, $"Blacklist face detected: Rashid Saleem at {GateA}.", "Critical", t.Sighting(GateA, rashid, category: PersonCategory.Blacklist));
        t.Sighting(GateA, amna, minute: 1);
        t.Unknown(GateA);
        t.Unknown(GateA);
        t.Incident("Fence cut");                                            // open, nobody's
        t.Incident("Lost card", IncidentWorkflow.Assigned, "operator1");
        t.Incident("Old case", IncidentWorkflow.Closed);

        string html = await t.RenderAsync<Overview>();

        // In order: what is down, then what waits for a person, then the tips.
        Assert.Equal(
            ["Gate B is offline", "1 open alert", "2 unknown faces to review", "1 open incident has no owner", "1 person has no camera photo yet"],
            Regex.Matches(html, @"<span class=""ov-task-what""[^>]*>([^<]*)</span>").Select(m => m.Groups[1].Value));
        Assert.Equal(
            ["/cameras", "/alerts", "/unknowns", "/incidents", "/persons"],
            Regex.Matches(html, @"<a class=""ov-go"" href=""([^""]*)""[^>]*>(Open cameras|Open alerts|Review|Open incidents|Open people)</a>")
                .Select(m => m.Groups[1].Value));
        Assert.Contains("Adding one makes recognition faster.", html);
        Assert.DoesNotContain("Nothing to fix today.", html);
        Assert.DoesNotContain("[Group:", html);                             // the stored name's bracket part is never shown

        // Health: the camera card counts the enabled cameras and names the one that is down.
        Assert.Contains("1 of 2 online", html);
        Assert.Matches(@"Gate B offline since \d\d:\d\d", html);
        Assert.Contains("1 turned off", html);
        Assert.Contains(">Recognition</span>", html);

        // Numbers: two people were seen, one of them on the watchlist; one alert was raised today.
        Assert.Equal(
            ["2", "2", "1", "0", "1", "1"],
            Regex.Matches(html, @"<span class=""ov-num-value""[^>]*>([^<]*)</span>").Select(m => m.Groups[1].Value));
        Assert.Contains("0 acknowledged, 1 open", html);

        // The open-alert number is the sidebar badge's number.
        await t.OpenAlerts.RefreshAsync();
        Assert.Equal(1, t.OpenAlerts.Count);
    }

    [Fact]
    public async Task RecentChanges_AreTheNewestFiveThingsStaffDid_InPlainWords()
    {
        using var t = new Ui4PageHost(AccessControl.Admin, address: Address);
        t.Audit("admin", "CameraCreated", GateB, minutesAgo: 70);
        t.Audit("admin", "UserCreated", "operator2", minutesAgo: 60);
        t.Audit("operator2", "LoginSucceeded", "operator2", minutesAgo: 50);            // sign-ins are not changes
        t.Audit("operator2", "PersonEnrolled", "PersonId 12: Sana Malik", minutesAgo: 40);
        t.Audit("admin", "ScopeChanged", "operator2", minutesAgo: 30);
        t.Audit("operator2", "LoginFailed", "operator2", minutesAgo: 25);
        t.Audit("admin", "AlertAcknowledged", "alert #31", minutesAgo: 20);
        t.Audit("operator2", "UnknownDismissed", "unknown#5", minutesAgo: 10);

        string html = await t.RenderAsync<Overview>();

        var lines = Regex.Matches(html, @"<span class=""ov-change-text""[^>]*>(.*?)</span>", RegexOptions.Singleline)
            .Select(m => Regex.Replace(Regex.Replace(m.Groups[1].Value, "<[^>]+>", ""), @"\s+", " ").Trim())
            .ToList();
        Assert.Equal(
        [
            "operator2 dismissed unknown face no. 5",
            "admin acknowledged alert no. 31",
            "admin changed what operator2 can see",
            "operator2 enrolled Sana Malik",
            "admin created the account operator2"
        ], lines);

        Assert.DoesNotContain("LoginSucceeded", html);
        Assert.DoesNotContain("details stay on the audit page", html);      // the audit page has the details
        Assert.Matches(@"<strong[^>]*>Sana Malik</strong>", html);
        Assert.Equal(5, Ui4PageHost.Count(html, "class=\"ov-change\""));
        Assert.DoesNotContain("No changes by staff yet.", html);
    }

    [Fact]
    public async Task RecentActivity_IsADenseTableOfTheNewestRecords_WithOneActionEach()
    {
        using var t = new Ui4PageHost(AccessControl.Admin, address: Address);
        t.Camera(GateA);
        int rashid = t.Person("Rashid Saleem");
        int amna = t.Person("Amna Riaz");
        t.Sighting(GateA, amna, minute: 1);
        t.Sighting(GateA, rashid, minute: 2, category: PersonCategory.Blacklist);
        t.Sighting(GateA, null, minute: 3);                                 // nobody known
        t.Plate(GateA, "ABC123", minute: 4);

        string html = await t.RenderAsync<Overview>();

        Assert.Contains(">Recent activity</h2>", html);
        Assert.Contains("role=\"table\"", html);
        Assert.Equal(
            ["Time", "Name or plate", "Device", "Match", "Outcome", "Action"],
            Regex.Matches(html, @"role=""columnheader""[^>]*>([^<]*)</span>").Select(m => m.Groups[1].Value));

        // Newest first, both streams together (the Live page's feed).
        Assert.Equal(
            ["ABC123", "Unknown person", "Rashid Saleem", "Amna Riaz"],
            Regex.Matches(html, @"<span class=""ov-who""[^>]*>([^<]*)</span>").Select(m => m.Groups[1].Value));
        Assert.Equal(4 * 6, Ui4PageHost.Count(html, "role=\"cell\""));

        // The outcome is the stored one; the watchlist row is marked; a plate has no face score.
        Assert.Single(Regex.Matches(html, @"class=""ov-row is-flag"""));
        Assert.Contains(">Watchlist</span>", html);
        Assert.Contains(">Plate read</span>", html);
        Assert.Contains(">0.80</span>", html);
        Assert.Contains(">-</span>", html);

        // One action a row: the first link All activity offers an Administrator.
        Assert.Equal(
            ["Open vehicles", "Review unknown faces", "Open person", "Open person"],
            Regex.Matches(html, @"<a class=""ov-act"" href=""[^""]*""[^>]*>([^<]*)</a>").Select(m => m.Groups[1].Value));
        Assert.Contains("Showing 4 of 4 today", html);
        Assert.Contains("href=\"/activity\"", html);

        // The cameras card stands with the numbers, and the camera has its own line.
        Assert.Contains(">Cameras</h2>", html);
        Assert.Contains("class=\"ov-cam\"", html);
    }

    [Fact]
    public void ARowsAction_Score_AndMark_AreAllActivitysOwn()
    {
        static ActivityRecordDto Record(string key, ActivitySubjectKind subject, ActivityOutcome outcome, bool watchlist, double? score) =>
            new(key, 1, NowLocal, ActivityPanelKind.Observations, ActivityDeviceKind.Camera, GateA, GateA, subject, "Someone", 7, "", "",
                "Entry", "Grant", "Normal", outcome, null, null, false, false, watchlist, score);

        var known = Record("F1", ActivitySubjectKind.Person, ActivityOutcome.Recognised, watchlist: false, score: 0.618);
        Assert.Equal("0.62", OverviewView.ScoreOf(known));
        Assert.False(OverviewView.IsFlagged(known));
        Assert.Equal(ActivityView.Links(known, AccessControl.Admin)[0], OverviewView.ActionOf(known));

        var plate = Record("V1", ActivitySubjectKind.Vehicle, ActivityOutcome.WatchlistPlate, watchlist: false, score: null);
        Assert.Equal("-", OverviewView.ScoreOf(plate));
        Assert.True(OverviewView.IsFlagged(plate));
        Assert.Equal("/vehicles", OverviewView.ActionOf(plate)?.Href);

        Assert.Equal(3, OverviewView.LeadNumbers);
        Assert.Equal("Recent activity", OverviewView.RecentHeading);
    }

    [Theory]
    [InlineData(AccessControl.Operator)]
    [InlineData(AccessControl.Viewer)]
    public async Task AnyoneElse_GetsNothingOfThePage_AndIsTakenToLive(string role)
    {
        using var t = new Ui4PageHost(role, address: Address);
        t.Audit("admin", "UserCreated", "operator2");
        t.Camera(GateA);

        string html = await t.RenderAsync<Overview>();

        Assert.Equal("/live", t.NavigatedTo);
        Assert.DoesNotContain("Overview</h1>", html);
        Assert.DoesNotContain("ov-page", html);
        Assert.DoesNotContain("operator2", html);

        // Nothing was read for this account but its own scope.
        Assert.DoesNotContain(nameof(GetAuditEntriesQuery), t.Mediator.Sent);
        Assert.DoesNotContain(nameof(GetLiveBoardQuery), t.Mediator.Sent);
        Assert.DoesNotContain(nameof(GetServiceHealthQuery), t.Mediator.Sent);
    }

    [Fact]
    public async Task WhenTheFirstLoadFails_ThePageSaysSo_AndOffersRetry()
    {
        using var t = new Ui4PageHost(AccessControl.Admin, address: Address);
        t.Mediator.Fail = typeof(GetServiceHealthQuery);

        string html = await t.RenderAsync<Overview>();

        Assert.Contains("role=\"alert\"", html);
        Assert.Contains(OverviewView.LoadFailedLine, html);
        Assert.Contains(">Retry</button>", html);
        Assert.DoesNotContain("Nothing to fix today.", html);               // nothing is claimed that was not read
        Assert.DoesNotContain("The database is not available.", html);      // no exception text on the page
    }
}
