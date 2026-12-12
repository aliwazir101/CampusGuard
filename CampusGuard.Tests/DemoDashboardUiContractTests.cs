using System.Text.RegularExpressions;
using Xunit;

namespace CampusGuard.Tests;

public sealed class DemoDashboardUiContractTests
{
    [Fact]
    public void Navigation_UsesApprovedOperationalGroupsAndRoutes()
    {
        // UI-1: the approved menu is NavigationModel (3 groups by the user's
        // job), and NavMenu.razor only draws it. Every route and the roles
        // that see it are pinned in Ui1NavigationModelTests; here: the
        // groups, the routes this test always guarded, and that the sidebar
        // has no list of its own any more.
        var groups = CampusGuard.Web.Navigation.NavigationModel.Groups;
        Assert.Equal(new[] { "Daily work", "Records", "Setup" }, groups.Select(group => group.Label));

        var routes = groups
            .SelectMany(group => group.Items)
            .SelectMany(item => item.Tabs)
            .Select(tab => tab.Route)
            .ToList();
        foreach (string route in new[] { "/", "/live", "/entry-exit", "/camera-matches", "/vehicles", "/restricted-areas", "/unknowns", "/system-health" })
            Assert.Contains(route, routes);
        Assert.Equal(24, routes.Count);   // UI-4 added /live

        string source = ReadSource("CampusGuard.Web", "Components", "Layout", "NavMenu.razor");
        Assert.True(source.Contains("NavigationModel.Menu(", StringComparison.Ordinal));
        Assert.True(source.Contains("href=\"@item.Href\"", StringComparison.Ordinal));
        foreach (string old in new[] { "Live Operations", "Security Response", "Management", "Insights", "href=\"entry-exit\"", "IsInRole" })
            Assert.False(source.Contains(old, StringComparison.Ordinal), $"NavMenu.razor still has its own menu: {old}");
    }

    // UI-4: the old first page (Home.razor) became Overview (/) and Live (/live).
    // The four tests below are the old "Dashboard_..." tests, pointed at the new pages.

    private static string[] FirstPages() =>
    [
        ReadSource("CampusGuard.Web", "Components", "Pages", "Overview.razor"),
        ReadSource("CampusGuard.Web", "Components", "Pages", "Live.razor")
    ];

    private static string[] FirstPageSources() =>
    [
        .. FirstPages(),
        ReadSource("CampusGuard.Web", "Components", "Pages", "OverviewView.cs"),
        ReadSource("CampusGuard.Web", "Components", "Pages", "LiveView.cs")
    ];

    private static string[] FirstPageSheets() =>
    [
        ReadSource("CampusGuard.Web", "Components", "Pages", "Overview.razor.css"),
        ReadSource("CampusGuard.Web", "Components", "Pages", "Live.razor.css")
    ];

    [Fact]
    public void FirstPages_PreserveAccessObservationAndAlertSeparation()
    {
        string live = ReadSource("CampusGuard.Web", "Components", "Pages", "Live.razor");
        string view = ReadSource("CampusGuard.Web", "Components", "Pages", "LiveView.cs");
        string board = ReadSource("CampusGuard.Core", "Application", "Dashboard", "LiveBoard.cs");

        // The feed is All activity's own query: access records and camera sightings stay two
        // lists with their own outcome words, and are only merged by time for showing.
        Assert.True(live.Contains("new GetActivityFeedQuery(", StringComparison.Ordinal));
        Assert.True(live.Contains("LiveView.Feed(_state.Observations, _state.Access)", StringComparison.Ordinal));
        Assert.True(live.Contains("Text=\"@record.OutcomeLabel\"", StringComparison.Ordinal));

        // Alerts come from the alert list, never from a sighting; "Needs attention" is alerts and devices.
        Assert.True(live.Contains("new GetRecentAlertsQuery(", StringComparison.Ordinal));
        // UI-PLAN P4b: and the camera tiles (the state the top-bar pill uses).
        Assert.True(live.Contains("NeedsAttention.Build(_alerts, devices, _now, _tiles)", StringComparison.Ordinal));

        // Entries and exits are counted from access records only; a camera sighting is never an entry.
        Assert.True(board.Contains("ActivityOutcomes.FromAccess", StringComparison.Ordinal));
        Assert.True(view.Contains("today.AccessRecords", StringComparison.Ordinal));
        foreach (string source in FirstPageSources())
        {
            Assert.False(source.Contains("Camera Observation Entry", StringComparison.OrdinalIgnoreCase));
            Assert.False(source.Contains("Security Alert", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void FirstPages_UseRuntimeNumbersInsteadOfHardCodedDemoCounts()
    {
        string overview = ReadSource("CampusGuard.Web", "Components", "Pages", "Overview.razor");
        string live = ReadSource("CampusGuard.Web", "Components", "Pages", "Live.razor");

        // Every number comes from a query of today, in the account's scope.
        foreach (string page in new[] { overview, live })
        {
            Assert.True(page.Contains("new GetLiveBoardQuery(_ctx.Scope)", StringComparison.Ordinal));
            Assert.True(page.Contains("new GetUnknownReviewQueueQuery(_ctx.Scope)", StringComparison.Ordinal));
            Assert.True(page.Contains("OpenAlertCounter.CountOpen(", StringComparison.Ordinal));
            Assert.True(page.Contains("_board.Today", StringComparison.Ordinal));
        }

        Assert.True(live.Contains("LiveView.Numbers(_board.Today", StringComparison.Ordinal));
        Assert.True(live.Contains("new GetVisitorsQuery(_ctx.Scope)", StringComparison.Ordinal));     // "Visitors inside now"
        Assert.True(overview.Contains("OverviewView.Numbers(_board.Today", StringComparison.Ordinal));

        // No figure is typed into the markup or the words.
        foreach (string source in FirstPageSources())
        {
            Assert.False(source.Contains(">1,248<", StringComparison.Ordinal));
            Assert.False(source.Contains(">11/12<", StringComparison.Ordinal));
            Assert.False(Regex.IsMatch(source, @">\s*\d[\d,./%]*\s*</"), "a number is typed into the page");
            Assert.False(Regex.IsMatch(source, @"\b\d+\s*%"), "a percentage is typed into the page");
        }
    }

    [Fact]
    public void Live_ShowsEightRecentMixedRows()
    {
        string live = ReadSource("CampusGuard.Web", "Components", "Pages", "Live.razor");
        string view = ReadSource("CampusGuard.Web", "Components", "Pages", "LiveView.cs");

        Assert.True(view.Contains("public const int FeedCount = 8;", StringComparison.Ordinal));
        Assert.True(view.Contains(".Take(count)", StringComparison.Ordinal));
        Assert.True(live.Contains("@foreach (var record in _feed)", StringComparison.Ordinal));
        Assert.True(live.Contains("href=\"/activity\"", StringComparison.Ordinal));                  // "See all activity"
    }

    [Fact]
    public void Overview_ShowsOnlyHealthCardsThatHaveASource_AndNoSchematicZone()
    {
        string overview = ReadSource("CampusGuard.Web", "Components", "Pages", "Overview.razor");
        string cards = ReadSource("CampusGuard.Core", "Application", "Dashboard", "OverviewBoard.cs");

        // The cards are built from the health sources (cameras, recognition, database, alert delivery).
        Assert.True(overview.Contains("HealthCards.Build(_health, tiles, _board.CamerasTurnedOff, _now)", StringComparison.Ordinal));
        Assert.True(overview.Contains("new GetServiceHealthQuery()", StringComparison.Ordinal));
        Assert.True(overview.Contains("@foreach (var card in _cards)", StringComparison.Ordinal));
        foreach (string heading in new[] { "\"Cameras\"", "\"Recognition\"", "\"Database\"", "\"Alert delivery\"" })
            Assert.True(cards.Contains(heading, StringComparison.Ordinal), heading);

        // What the system cannot tell is not on either page: no zone schematic, no storage,
        // backup or event-hub status typed in.
        foreach (string source in FirstPageSources())
        {
            foreach (string gone in new[]
                     {
                         "Operational Zone Overview", "Schematic view", "Web Console", "Event Hub", "Camera Network",
                         "Evidence Storage", "ANPR Engine", "Facial Recognition", "Last backup", "Storage"
                     })
            {
                Assert.False(source.Contains(gone, StringComparison.Ordinal), gone);
            }
        }
    }

    [Fact]
    public void Shell_ProvidesOperatorGreetingPktTimeSearchAndSystemHealthLink()
    {
        string source = ReadSource("CampusGuard.Web", "Components", "Layout", "MainLayout.razor");

        Assert.True(source.Contains("Good Morning", StringComparison.Ordinal));
        Assert.True(source.Contains("Good Afternoon", StringComparison.Ordinal));
        Assert.True(source.Contains("Good Evening", StringComparison.Ordinal));
        // UI-PLAN P4: the zone is the server's ("PKT" in Pakistan) and the hint names what is searched.
        Assert.True(source.Contains("ShellClock.Zone(TimeZoneInfo.Local, DateTime.UtcNow)", StringComparison.Ordinal));
        Assert.Equal("PKT", CampusGuard.Web.Navigation.ShellClock.Zone(TimeZoneInfo.FindSystemTimeZoneById("Pakistan Standard Time"), DateTime.UtcNow));
        Assert.True(source.Contains("placeholder=\"@ShellSearch.Placeholder\"", StringComparison.Ordinal));
        Assert.Equal("Search people, plates, cameras or cards", CampusGuard.Web.Navigation.ShellSearch.Placeholder);
        Assert.True(source.Contains("href=\"system-health\"", StringComparison.Ordinal));
    }

    [Fact]
    public void ApprovedUiFiles_DoNotUseMiniatureOperationalText()
    {
        string[] files =
        [
            ReadSource("CampusGuard.Web", "Components", "Layout", "MainLayout.razor.css"),
            ReadSource("CampusGuard.Web", "Components", "Layout", "NavMenu.razor.css"),
            .. FirstPageSheets()                                             // UI-4: Overview and Live
        ];

        foreach (string css in files)
        {
            foreach (Match match in Regex.Matches(css, @"font-size:\s*(\d+)px", RegexOptions.IgnoreCase))
            {
                int size = int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                Assert.True(size >= 12, $"Found miniature font-size: {size}px");
            }
        }
    }

    [Fact]
    public void ApprovedUiFiles_AreStaticAndDoNotCopyStitchRuntimeDependencies()
    {
        string combined = string.Join("\n", (string[])
        [
            ReadSource("CampusGuard.Web", "Components", "Layout", "MainLayout.razor"),
            ReadSource("CampusGuard.Web", "Components", "Layout", "NavMenu.razor"),
            ReadSource("CampusGuard.Web", "Components", "Layout", "MainLayout.razor.css"),
            ReadSource("CampusGuard.Web", "Components", "Layout", "NavMenu.razor.css"),
            .. FirstPageSources(),                                           // UI-4: Overview and Live
            .. FirstPageSheets()
        ]);

        Assert.False(combined.Contains("cdn.tailwindcss.com", StringComparison.OrdinalIgnoreCase));
        Assert.False(combined.Contains("fonts.googleapis.com", StringComparison.OrdinalIgnoreCase));
        Assert.False(combined.Contains("animate-pulse", StringComparison.OrdinalIgnoreCase));
        Assert.False(combined.Contains("animate-ping", StringComparison.OrdinalIgnoreCase));
        Assert.False(combined.Contains("@keyframes", StringComparison.OrdinalIgnoreCase));

        // UI-4: the two first pages name no outside host at all (no CDN, no web font, no remote picture).
        foreach (string source in FirstPageSources().Concat(FirstPageSheets()))
        {
            Assert.False(source.Contains("http://", StringComparison.OrdinalIgnoreCase));
            Assert.False(source.Contains("https://", StringComparison.OrdinalIgnoreCase));
            Assert.False(Regex.IsMatch(source, @"(src|href)\s*=\s*""//"), "a protocol-relative address");
        }

        foreach (string sheet in FirstPageSheets())
        {
            Assert.False(sheet.Contains("@import", StringComparison.OrdinalIgnoreCase));
            Assert.False(sheet.Contains("url(", StringComparison.OrdinalIgnoreCase));
        }

        foreach (Match match in Regex.Matches(
                     combined,
                     @"\btransition\s*:\s*([^;]+);",
                     RegexOptions.IgnoreCase))
        {
            string value = match.Groups[1].Value.Trim();
            Assert.True(
                value.Equals("none", StringComparison.OrdinalIgnoreCase) ||
                value.StartsWith("none ", StringComparison.OrdinalIgnoreCase),
                $"Found active transition declaration: {match.Value}");
        }
    }

    private static string ReadSource(params string[] parts)
    {
        DirectoryInfo? current = new(AppContext.BaseDirectory);

        while (current is not null && !File.Exists(Path.Combine(current.FullName, "CampusGuard.slnx")))
            current = current.Parent;

        Assert.NotNull(current);

        string path = parts.Aggregate(current!.FullName, (path, part) => Path.Combine(path, part));
        Assert.True(File.Exists(path), $"Expected source file was not found: {path}");
        return File.ReadAllText(path);
    }
}
