using System.Reflection;
using CampusGuard.Core.Application.Common;
using CampusGuard.Web.Navigation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Configuration;

namespace CampusGuard.Tests;

/// <summary>
/// UI-1: the menu model. What each role sees in the sidebar, the tab strip
/// and the command palette, and that the model still agrees with the pages
/// (routes and <c>[Authorize]</c> roles), so a renamed or re-permissioned
/// page breaks a test instead of leaving a dead link.
/// </summary>
public class Ui1NavigationModelTests
{
    private const string Admin = AccessControl.Admin;
    private const string Operator = AccessControl.Operator;
    private const string Viewer = AccessControl.Viewer;

    private static readonly string[] AllRoles = [Admin, Operator, Viewer];

    /// <summary>Routable pages that are deliberately not in the menu.</summary>
    private static readonly string[] PagesOutsideTheMenu =
    [
        "/login",
        "/change-password",
        "/coming-soon/{ModuleName}",
        "/Error",
        "/not-found",
        "/no-access"            // UI-4: "You do not have access to this page"
    ];

    // ---- the sidebar, role by role -------------------------------------

    [Fact]
    public void Admin_SeesElevenItemsInThreeGroups()
    {
        // UI-4: Overview and Live are two items; Live comes right after Overview.
        string[] expected =
        [
            "Daily work",
            "  Overview -> / [Overview=/]",
            "  Live -> /live [Live=/live]",
            "  All activity -> /activity [Latest records=/activity, Entry and exit=/entry-exit, Camera sightings=/camera-matches]",
            "  Alerts -> /alerts [Open alerts=/alerts, Unknown faces=/unknowns, Incidents=/incidents]",
            "  Visitors -> /visitors [Visitors=/visitors]",
            "Records",
            "  People & vehicles -> /persons [People=/persons, Vehicles=/vehicles, Cards & tags=/credentials]",
            "  Reports -> /attendance [Attendance=/attendance, Daily reports=/reports, Trends=/analytics]",
            "Setup",
            "  Cameras & devices -> /cameras [Cameras & devices=/cameras]",
            "  Access rules -> /access-profiles [Access profiles=/access-profiles, Restricted areas=/restricted-areas]",
            "  Users & roles -> /users [Users & roles=/users]",
            "  System -> /system-health [Health=/system-health, Logs=/system-logs, Audit log=/audit]"
        ];

        var menu = NavigationModel.Menu(Admin, supportTools: false);

        Assert.Equal(expected, Describe(menu));
        Assert.Equal(3, menu.Count);
        Assert.Equal(11, menu.Sum(group => group.Items.Count));
    }

    [Fact]
    public void Admin_WithSupportTools_GetsTheTwoAnprTabsUnderSystem()
    {
        var system = NavigationModel.Menu(Admin, supportTools: true)
            .SelectMany(group => group.Items)
            .Single(item => item.Id == "system");

        Assert.Equal(
            new[] { "/system-health", "/system-logs", "/audit", "/anpr-dataset", "/anpr-readiness" },
            system.Tabs.Select(tab => tab.Href));
        Assert.Equal(11, NavigationModel.Menu(Admin, supportTools: true).Sum(group => group.Items.Count));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Operator_SeesSixItemsInTwoGroups_AndNoSetup(bool supportTools)
    {
        string[] expected =
        [
            "Daily work",
            "  Live -> /live [Live=/live]",
            "  All activity -> /activity [Latest records=/activity, Entry and exit=/entry-exit, Camera sightings=/camera-matches]",
            "  Alerts -> /alerts [Open alerts=/alerts, Unknown faces=/unknowns, Incidents=/incidents]",
            "  Visitors -> /visitors [Visitors=/visitors]",
            "Records",
            "  People & vehicles -> /persons [People=/persons, Vehicles=/vehicles, Cards & tags=/credentials]",
            "  Reports -> /attendance [Attendance=/attendance, Daily reports=/reports, Trends=/analytics]"
        ];

        var menu = NavigationModel.Menu(Operator, supportTools);

        Assert.Equal(expected, Describe(menu));
        Assert.Equal(2, menu.Count);
        Assert.Equal(6, menu.Sum(group => group.Items.Count));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Viewer_SeesSixItems_OnlyTheAlertTabsAViewerMayOpen_AndNoCardsTab(bool supportTools)
    {
        string[] expected =
        [
            "Daily work",
            "  Live -> /live [Live=/live]",
            "  All activity -> /activity [Latest records=/activity, Entry and exit=/entry-exit, Camera sightings=/camera-matches]",
            "  Alerts -> /unknowns [Unknown faces=/unknowns, Incidents=/incidents]",
            "  Visitors -> /visitors [Visitors=/visitors]",
            "Records",
            "  People & vehicles -> /persons [People=/persons, Vehicles=/vehicles]",
            "  Reports -> /attendance [Attendance=/attendance, Daily reports=/reports, Trends=/analytics]"
        ];

        var menu = NavigationModel.Menu(Viewer, supportTools);

        Assert.Equal(expected, Describe(menu));
        Assert.Equal(2, menu.Count);
        Assert.Equal(6, menu.Sum(group => group.Items.Count));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Supervisor")]
    public void AnUnknownRole_GetsTheViewersMenu(string? role)
    {
        Assert.Equal(
            Describe(NavigationModel.Menu(Viewer, supportTools: true)),
            Describe(NavigationModel.Menu(role, supportTools: true)));
    }

    [Fact]
    public void EveryMenuLink_IsOneThePageLetsThatRoleOpen()
    {
        foreach (string role in AllRoles)
        {
            foreach (bool supportTools in new[] { false, true })
            {
                foreach (var item in NavigationModel.Menu(role, supportTools).SelectMany(group => group.Items))
                {
                    Assert.True(NavigationModel.CanOpen(item.Href, role), $"{role}: {item.Label} links to {item.Href}");
                    Assert.Equal(item.Tabs[0].Href, item.Href);

                    foreach (var tab in item.Tabs)
                        Assert.True(NavigationModel.CanOpen(tab.Href, role), $"{role}: tab {tab.Label} links to {tab.Href}");
                }
            }
        }
    }

    // ---- the model against the pages -----------------------------------

    [Fact]
    public void EveryTabRoute_IsARealPage()
    {
        var pages = PageRoutes();

        foreach (var tab in AllTabs())
            Assert.True(pages.ContainsKey(tab.Route), $"No @page \"{tab.Route}\" for the tab \"{tab.Label}\".");
    }

    [Fact]
    public void EveryRoute_IsInTheMenuOnce()
    {
        var routes = AllTabs().Select(tab => tab.Route).ToList();

        Assert.Equal(routes.Count, routes.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(24, routes.Count);   // UI-4 added /live
    }

    [Fact]
    public void EveryRoutablePage_IsInTheMenuOrOnTheNamedExclusionList()
    {
        var inMenu = AllTabs().Select(tab => tab.Route).ToHashSet(StringComparer.Ordinal);
        var pages = PageRoutes().Keys.ToList();

        foreach (string route in pages)
        {
            Assert.True(
                inMenu.Contains(route) || PagesOutsideTheMenu.Contains(route),
                $"The page \"{route}\" is neither in NavigationModel nor on the exclusion list.");
        }

        // The exclusion list names real pages only.
        foreach (string excluded in PagesOutsideTheMenu)
        {
            Assert.Contains(excluded, pages);
            Assert.DoesNotContain(excluded, inMenu);
        }
    }

    [Fact]
    public void EveryTabsRoles_AreThePagesOwnAuthorizeRoles()
    {
        var pages = PageRoutes();

        foreach (var tab in AllTabs())
        {
            string[] pageRoles = AuthorizeRoles(pages[tab.Route]);
            string[] modelRoles = tab.PageRoles.OrderBy(role => role, StringComparer.Ordinal).ToArray();

            // Not wider than the page (no dead links), and not narrower either:
            // the tab strip follows page permission.
            Assert.True(
                pageRoles.SequenceEqual(modelRoles),
                $"{tab.Route}: the page allows [{string.Join(", ", pageRoles)}], the menu model says [{string.Join(", ", modelRoles)}].");
        }
    }

    [Fact]
    public void ThePagePermissions_AreTheOnesUi1Found()
    {
        var expected = new Dictionary<string, string[]>
        {
            ["/"] = [Admin],              // UI-4: Overview is the Administrator's page
            ["/live"] = AllRoles,         // UI-4: what "/" was for everyone
            ["/activity"] = AllRoles,
            ["/entry-exit"] = AllRoles,
            ["/camera-matches"] = AllRoles,
            ["/alerts"] = [Admin, Operator],
            ["/unknowns"] = AllRoles,
            ["/incidents"] = AllRoles,
            ["/visitors"] = AllRoles,
            ["/persons"] = AllRoles,
            ["/vehicles"] = AllRoles,
            ["/credentials"] = AllRoles,
            ["/attendance"] = AllRoles,
            ["/reports"] = AllRoles,
            ["/analytics"] = AllRoles,
            ["/cameras"] = [Admin],
            ["/access-profiles"] = [Admin],
            ["/restricted-areas"] = [Admin],
            ["/users"] = [Admin],
            ["/system-health"] = AllRoles,
            ["/system-logs"] = [Admin, Operator],
            ["/audit"] = [Admin],
            ["/anpr-dataset"] = [Admin],
            ["/anpr-readiness"] = [Admin]
        };

        var model = AllTabs().ToDictionary(tab => tab.Route, tab => tab.PageRoles.ToArray());

        Assert.Equal(expected.Keys.OrderBy(route => route, StringComparer.Ordinal),
            model.Keys.OrderBy(route => route, StringComparer.Ordinal));
        foreach (var (route, roles) in expected)
            Assert.Equal(roles, model[route]);
    }

    [Fact]
    public void MenuOnlyLimits_AreTheThreeTheOwnerApproved()
    {
        // Setup: in the Administrator's menu only.
        var setup = NavigationModel.Groups.Single(group => group.Label == "Setup");
        Assert.Equal(new[] { Admin }, setup.MenuRoles);
        Assert.All(NavigationModel.Groups.Where(group => group.Label != "Setup"),
            group => Assert.Equal(AllRoles, group.MenuRoles));

        // Cards & tags: no link for a Viewer. Nothing else is hidden per role.
        var hidden = AllTabs().Where(tab => tab.HiddenFor.Count > 0).ToList();
        Assert.Equal("/credentials", Assert.Single(hidden).Route);
        Assert.Equal(new[] { Viewer }, hidden[0].HiddenFor);

        // The two ANPR tools: support tools, and Administrator pages.
        var tools = AllTabs().Where(tab => tab.SupportTool).ToList();
        Assert.Equal(new[] { "/anpr-dataset", "/anpr-readiness" }, tools.Select(tab => tab.Route));
        Assert.All(tools, tab => Assert.Equal(new[] { Admin }, tab.PageRoles));
    }

    // ---- paths ---------------------------------------------------------

    [Theory]
    [InlineData("/incidents?alertId=5", "Alerts", "Incidents")]
    [InlineData("incidents?alertId=5", "Alerts", "Incidents")]
    [InlineData("https://localhost:5194/incidents?alertId=5#top", "Alerts", "Incidents")]
    [InlineData("/Incidents/", "Alerts", "Incidents")]
    [InlineData("/incidents/12", "Alerts", "Incidents")]
    [InlineData("/alerts", "Alerts", "Open alerts")]
    [InlineData("/unknowns", "Alerts", "Unknown faces")]
    [InlineData("/camera-matches?person=3", "All activity", "Camera sightings")]
    [InlineData("/credentials", "People & vehicles", "Cards & tags")]
    [InlineData("/analytics", "Reports", "Trends")]
    [InlineData("/restricted-areas", "Access rules", "Restricted areas")]
    [InlineData("/anpr-readiness", "System", "ANPR readiness")]
    [InlineData("/", "Overview", "Overview")]
    [InlineData("", "Overview", "Overview")]
    [InlineData("http://localhost:5142/", "Overview", "Overview")]
    [InlineData("/live", "Live", "Live")]
    [InlineData("http://localhost:5142/live?x=1", "Live", "Live")]
    public void APath_BelongsToItsMenuItemAndTab(string path, string item, string tab)
    {
        var match = NavigationModel.Match(path);

        Assert.NotNull(match);
        Assert.Equal(item, match!.Item.Label);
        Assert.Equal(tab, match.Tab.Label);
    }

    [Theory]
    [InlineData("/login")]
    [InlineData("/change-password")]
    [InlineData("/not-found")]
    [InlineData("/Error")]
    [InlineData("/coming-soon/Reports")]
    [InlineData("/alertsx")]
    [InlineData("/attendance.csv")]
    [InlineData("/nothing-here")]
    public void APathOutsideTheMenu_HasNoPlace(string path)
    {
        Assert.Null(NavigationModel.Match(path));
        foreach (string role in AllRoles)
            Assert.Null(NavigationModel.Section(path, role, supportTools: true));
    }

    [Fact]
    public void TheFirstItem_IsOverviewForAnAdmin_AndLiveForTheOthers()
    {
        // UI-4: two pages. The first item of each role's menu is its first page.
        Assert.Equal("Overview", FirstItem(Admin).Label);
        Assert.Equal("Live", FirstItem(Operator).Label);
        Assert.Equal("Live", FirstItem(Viewer).Label);

        Assert.Equal("/", FirstItem(Admin).Href);
        Assert.Equal("/live", FirstItem(Operator).Href);
        Assert.Equal("/live", FirstItem(Viewer).Href);
        Assert.All(AllRoles, role => Assert.Equal(FirstItem(role).Href, NavigationModel.LandingRoute(role)));
        Assert.All(AllRoles, role => Assert.True(FirstItem(role).Active));
        Assert.NotEqual(FirstItem(Admin).Icon, FirstItem(Operator).Icon);

        // An Administrator has both, Live right after Overview; nobody else has a link to Overview.
        var daily = NavigationModel.Menu(Admin, supportTools: false, currentPath: "/live").First().Items;
        Assert.Equal(["Overview", "Live"], daily.Take(2).Select(item => item.Label));
        Assert.False(daily[0].Active);
        Assert.True(daily[1].Active);
        foreach (string role in new[] { Operator, Viewer })
            Assert.DoesNotContain(
                NavigationModel.Menu(role, supportTools: true).SelectMany(group => group.Items).SelectMany(item => item.Tabs),
                tab => tab.Href == "/");

        static MenuItem FirstItem(string role) =>
            NavigationModel.Menu(role, supportTools: false, currentPath: NavigationModel.LandingRoute(role)).First().Items.First();
    }

    public static TheoryData<string, string, string?> FirstPageRedirects => new()
    {
        { "/", Admin, null },                  // Overview is the Administrator's page
        { "/", Operator, "/live" },
        { "/", Viewer, "/live" },
        { "", Operator, "/live" },
        { "/?x=1", Viewer, "/live" },
        { "http://localhost:5142/", Operator, "/live" },
        { "/live", Operator, null },           // only Overview is redirected
        { "/cameras", Operator, null },        // any other page keeps its own answer
        { "/alerts", Viewer, null },
        { "/live", Admin, null }
    };

    [Theory]
    [MemberData(nameof(FirstPageRedirects))]
    public void Overview_SendsAnOperatorAndAViewerToLive(string path, string role, string? target)
    {
        var user = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
            [new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Role, role)], "test"));

        Assert.Equal(target, NavigationModel.RedirectFor(path, user));
    }

    [Fact]
    public void SomeoneWhoIsNotSignedIn_IsNeverSentToLive()
    {
        // Sign-in handles them; the redirect is only for an account that has no Overview.
        var nobody = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity());

        Assert.Null(NavigationModel.RedirectFor("/", nobody));
        Assert.Null(NavigationModel.RedirectFor("/", null));
    }

    [Fact]
    public void TheRedirect_IsWiredOnTheServerAndInTheRouter_AndSignInLandsOnTheRolesFirstPage()
    {
        string program = Source("CampusGuard.Web", "Program.cs");
        int redirect = program.IndexOf("NavigationModel.RedirectFor(context.Request.Path, context.User)", StringComparison.Ordinal);

        // Before authorization: the Overview page is never authorized, drawn or refused for them.
        Assert.True(redirect > program.IndexOf("app.UseAuthentication();", StringComparison.Ordinal));
        Assert.True(redirect < program.IndexOf("app.UseAuthorization();", StringComparison.Ordinal));
        Assert.Contains("NavigationModel.LandingRoute(user.Role)", program);

        string routes = Source("CampusGuard.Web", "Components", "Routes.razor");
        Assert.Contains("NavigationModel.AnswerWhenRefused(Navigation.Uri, auth.User)", routes);
        Assert.Contains("<RedirectToPage Href=\"@NavigationModel.LiveRoute\" />", routes);
        Assert.Contains("Navigation.NavigateTo(Href, replace: true);",
            Source("CampusGuard.Web", "Components", "Pages", "RedirectToPage.razor"));
    }

    [Fact]
    public void ADeepLink_HighlightsItsItemAndItsTab_AndNothingElse()
    {
        var menu = NavigationModel.Menu(Operator, supportTools: false, currentPath: "/incidents?alertId=5");
        var active = menu.SelectMany(group => group.Items).Where(item => item.Active).ToList();

        Assert.Equal("Alerts", Assert.Single(active).Label);
        Assert.Equal("Incidents", Assert.Single(active[0].Tabs, tab => tab.Active).Label);
    }

    [Fact]
    public void WithoutACurrentPath_NothingIsActive()
    {
        foreach (string role in AllRoles)
        {
            var items = NavigationModel.Menu(role, supportTools: true).SelectMany(group => group.Items).ToList();
            Assert.DoesNotContain(items, item => item.Active);
            Assert.DoesNotContain(items.SelectMany(item => item.Tabs), tab => tab.Active);
        }
    }

    [Fact]
    public void AnItemStaysActive_OnOneOfItsPagesTheMenuDoesNotLink()
    {
        // A Viewer who typed /credentials: the page opens (it has no role limit),
        // People & vehicles is lit, and no tab claims to be the current one.
        var people = NavigationModel.Menu(Viewer, supportTools: false, currentPath: "/credentials")
            .SelectMany(group => group.Items)
            .Single(item => item.Id == "people");

        Assert.True(people.Active);
        Assert.DoesNotContain(people.Tabs, tab => tab.Active);
    }

    // ---- the tab strip -------------------------------------------------

    [Fact]
    public void TabStrip_FollowsPagePermission_SoAnOperatorOnHealthKeepsLogs()
    {
        var section = NavigationModel.Section("/system-health", Operator, supportTools: false);

        Assert.NotNull(section);
        Assert.Equal("System", section!.Title);
        Assert.Equal(new[] { "Health=/system-health*", "Logs=/system-logs" }, Describe(section));

        // ...while the sidebar gives an Operator no Setup group at all.
        Assert.DoesNotContain(NavigationModel.Menu(Operator, supportTools: false), group => group.Label == "Setup");
    }

    [Theory]
    [InlineData(false, "Health=/system-health|Logs=/system-logs|Audit log=/audit*")]
    [InlineData(true, "Health=/system-health|Logs=/system-logs|Audit log=/audit*|ANPR dataset=/anpr-dataset|ANPR readiness=/anpr-readiness")]
    public void TabStrip_HidesTheAnprTools_UnlessSupportToolsAreOn(bool supportTools, string expected)
    {
        var section = NavigationModel.Section("/audit", Admin, supportTools);

        Assert.Equal(expected.Split('|'), Describe(section!));
    }

    [Fact]
    public void TabStrip_OnAnAnprTool_WhileSupportToolsAreOff_DoesNotLinkIt()
    {
        var section = NavigationModel.Section("/anpr-dataset", Admin, supportTools: false);

        Assert.Equal(new[] { "Health=/system-health", "Logs=/system-logs", "Audit log=/audit" }, Describe(section!));
    }

    [Fact]
    public void TabStrip_ForAViewer_ShowsOnlyWhatAViewerMayOpen()
    {
        Assert.Equal(
            new[] { "Unknown faces=/unknowns*", "Incidents=/incidents" },
            Describe(NavigationModel.Section("/unknowns", Viewer, supportTools: true)!));
        Assert.Equal(
            new[] { "People=/persons", "Vehicles=/vehicles*" },
            Describe(NavigationModel.Section("/vehicles", Viewer, supportTools: true)!));

        // One tab left (Health): nothing to choose, no strip.
        Assert.Null(NavigationModel.Section("/system-health", Viewer, supportTools: true));
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/visitors")]
    [InlineData("/cameras")]
    [InlineData("/users")]
    public void TabStrip_IsEmptyForASinglePageItem(string path)
    {
        Assert.Null(NavigationModel.Section(path, Admin, supportTools: true));
    }

    [Fact]
    public void TabStrip_MarksExactlyTheCurrentTab()
    {
        foreach (var tab in AllTabs())
        {
            var section = NavigationModel.Section(tab.Route + "?x=1", Admin, supportTools: true);
            if (section == null) continue;

            Assert.Equal(tab.Route, Assert.Single(section.Tabs, candidate => candidate.Active).Href);
        }
    }

    // ---- the command palette -------------------------------------------

    [Fact]
    public void Commands_UseThePlainNames_AndFollowTheMenu()
    {
        var admin = NavigationModel.Commands(Admin, supportTools: false);

        Assert.Equal(23, admin.Count);  // 22 linked tabs (UI-2 added Latest records, UI-4 Live) + Change password
        Assert.Contains(admin, command => command.Title == "Go to Live" && command.Href == "/live" && command.Shortcut == "g l");
        Assert.Contains(admin, command => command.Title == "Go to All activity › Latest records" && command.Href == "/activity");
        Assert.Contains(admin, command => command.Title == "Go to Overview" && command.Href == "/");
        Assert.Contains(admin, command => command.Title == "Go to Alerts › Unknown faces" && command.Href == "/unknowns");
        Assert.Contains(admin, command => command.Title == "Go to Users & roles" && command.Href == "/users");
        Assert.Contains(admin, command => command.Title == "Change password" && command.Href == "/change-password");
        Assert.DoesNotContain(admin, command => command.Href.StartsWith("/anpr-", StringComparison.Ordinal));
        Assert.Equal(25, NavigationModel.Commands(Admin, supportTools: true).Count);

        foreach (string role in AllRoles)
        {
            var commands = NavigationModel.Commands(role, supportTools: true);
            var menuLinks = NavigationModel.Menu(role, supportTools: true)
                .SelectMany(group => group.Items)
                .SelectMany(item => item.Tabs)
                .Select(tab => tab.Href)
                .Append(NavigationModel.ChangePasswordRoute);

            Assert.Equal(menuLinks, commands.Select(command => command.Href));
            Assert.All(commands, command => Assert.False(string.IsNullOrWhiteSpace(command.Icon)));
        }
    }

    [Fact]
    public void Commands_ForOperatorAndViewer_HaveNoSetupPages()
    {
        string[] setup = ["/cameras", "/access-profiles", "/restricted-areas", "/users", "/system-health", "/system-logs", "/audit"];

        foreach (string role in new[] { Operator, Viewer })
        {
            var commands = NavigationModel.Commands(role, supportTools: true);
            Assert.DoesNotContain(commands, command => setup.Contains(command.Href));
            Assert.Contains(commands, command => command.Title == "Go to Live" && command.Href == "/live");
            Assert.DoesNotContain(commands, command => command.Href == "/");
        }

        Assert.DoesNotContain(NavigationModel.Commands(Viewer, supportTools: true),
            command => command.Href is "/alerts" or "/credentials");
    }

    [Fact]
    public void Commands_AreAsciiTextApartFromTheSeparators()
    {
        // The old palette had broken emoji bytes in its list. Only the
        // "A > B" arrow and the middle dot are allowed outside ASCII.
        foreach (var command in NavigationModel.Commands(Admin, supportTools: true))
        {
            string text = command.Title + command.Detail + command.Shortcut;
            Assert.DoesNotContain(text, c => c > 127 && c != '›' && c != '·');
        }
    }

    [Fact]
    public void FindCommands_KeepsTheWholeList_InMenuOrder_ForAnEmptyQuery()
    {
        var commands = NavigationModel.Commands(Admin, supportTools: false);

        Assert.Same(commands, NavigationModel.FindCommands(commands, ""));
        Assert.Same(commands, NavigationModel.FindCommands(commands, "   "));
        Assert.Same(commands, NavigationModel.FindCommands(commands, null));
    }

    [Theory]
    [InlineData("unknown", "/unknowns")]
    [InlineData("UNKNOWN faces", "/unknowns")]
    [InlineData("alerts incidents", "/incidents")]       // every word must match
    [InlineData("camera matches", "/camera-matches")]    // the old menu name still finds the page
    [InlineData("password", "/change-password")]
    [InlineData("users", "/users")]
    public void FindCommands_MatchesEveryWord_InTheNameOrTheSecondLine(string query, string expected)
    {
        var found = NavigationModel.FindCommands(NavigationModel.Commands(Admin, supportTools: false), query);

        Assert.Equal(expected, Assert.Single(found).Href);
    }

    [Fact]
    public void FindCommands_FindsNothing_ForAPageTheRoleDoesNotHave()
    {
        Assert.Empty(NavigationModel.FindCommands(NavigationModel.Commands(Admin, supportTools: false), "zzz"));
        Assert.Empty(NavigationModel.FindCommands(NavigationModel.Commands(Operator, supportTools: true), "cameras devices"));
        Assert.Empty(NavigationModel.FindCommands(NavigationModel.Commands(Viewer, supportTools: true), "open alerts"));

        // The support tools are found only when the setting shows them.
        Assert.Empty(NavigationModel.FindCommands(NavigationModel.Commands(Admin, supportTools: false), "anpr dataset"));
        Assert.Equal("/anpr-dataset", Assert.Single(
            NavigationModel.FindCommands(NavigationModel.Commands(Admin, supportTools: true), "anpr dataset")).Href);
    }

    [Fact]
    public void Commands_TellTheOldNameWhereItChanged()
    {
        var commands = NavigationModel.Commands(Admin, supportTools: true);

        Assert.Equal("Daily work · was Camera Matches",
            commands.Single(command => command.Href == "/camera-matches").Detail);
        Assert.Equal("Daily work", commands.Single(command => command.Href == "/visitors").Detail);
    }

    [Theory]
    [InlineData("g h", "/")]
    [InlineData("g l", "/live")]
    [InlineData("g p", "/persons")]
    [InlineData("g v", "/vehicles")]
    [InlineData("g a", "/attendance")]
    [InlineData("g r", "/reports")]
    [InlineData("g c", "/cameras")]
    [InlineData("g u", "/users")]
    [InlineData("g s", "/change-password")]
    public void Shortcuts_KeepTheirLetters_AndLiveIsL_ForAnAdmin(string shortcut, string target)
    {
        Assert.Equal(target, NavigationModel.ShortcutTarget(shortcut, Admin, supportTools: false));
    }

    [Theory]
    [InlineData(Operator)]
    [InlineData(Viewer)]
    public void Shortcuts_DoNothing_ForPagesOutsideTheRolesMenu(string role)
    {
        Assert.Null(NavigationModel.ShortcutTarget("g c", role, supportTools: true));
        Assert.Null(NavigationModel.ShortcutTarget("g u", role, supportTools: true));
        // UI-4: "g h" is the first page, which is Live for them; "g l" is Live for everyone.
        Assert.Equal("/live", NavigationModel.ShortcutTarget("g h", role, supportTools: true));
        Assert.Equal("/live", NavigationModel.ShortcutTarget("g l", role, supportTools: true));
        Assert.Equal("/persons", NavigationModel.ShortcutTarget("g p", role, supportTools: true));
        Assert.Equal("/change-password", NavigationModel.ShortcutTarget("g s", role, supportTools: true));
        Assert.Null(NavigationModel.ShortcutTarget("g x", role, supportTools: true));
        Assert.Null(NavigationModel.ShortcutTarget(null, role, supportTools: true));
    }

    // ---- alerts, roles, configuration ----------------------------------

    [Fact]
    public void AlertsItem_LinksToTheFirstAlertsTabTheRoleMaySee()
    {
        Assert.Equal("/alerts", NavigationModel.AlertsItem(Admin, supportTools: false)!.Href);
        Assert.Equal("/alerts", NavigationModel.AlertsItem(Operator, supportTools: false)!.Href);
        Assert.Equal("/unknowns", NavigationModel.AlertsItem(Viewer, supportTools: false)!.Href);

        Assert.True(NavigationModel.CanOpen(NavigationModel.AlertsRoute, Admin));
        Assert.True(NavigationModel.CanOpen(NavigationModel.AlertsRoute, Operator));
        Assert.False(NavigationModel.CanOpen(NavigationModel.AlertsRoute, Viewer));
        Assert.False(NavigationModel.CanOpen("/login", Admin));
    }

    [Fact]
    public void RoleLabels_ArePlain()
    {
        Assert.Equal("Administrator", NavigationModel.RoleLabel(Admin));
        Assert.Equal("Operator", NavigationModel.RoleLabel(Operator));
        Assert.Equal("Viewer (view only)", NavigationModel.RoleLabel(Viewer));
        Assert.Equal("Viewer (view only)", NavigationModel.RoleLabel("nobody"));
    }

    [Fact]
    public void RoleOf_ReadsTheSignedInUsersRole_AndFallsBackToViewer()
    {
        Assert.Equal(Admin, NavigationModel.RoleOf(User(Admin)));
        Assert.Equal(Operator, NavigationModel.RoleOf(User(Operator)));
        Assert.Equal(Viewer, NavigationModel.RoleOf(User(Viewer)));
        Assert.Equal(Viewer, NavigationModel.RoleOf(User("Supervisor")));
        Assert.Equal(Viewer, NavigationModel.RoleOf(null));

        static System.Security.Claims.ClaimsPrincipal User(string role) => new(
            new System.Security.Claims.ClaimsIdentity(
                [new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Role, role)], "test"));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("false", false)]
    [InlineData("yes", false)]
    [InlineData("true", true)]
    [InlineData("True", true)]
    public void SupportTools_AreOffUnlessTheKeyIsTrue(string? value, bool expected)
    {
        var settings = new Dictionary<string, string?>();
        if (value != null) settings[NavigationModel.SupportToolsKey] = value;
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();

        Assert.Equal("Ui:ShowSupportTools", NavigationModel.SupportToolsKey);
        Assert.Equal(expected, NavigationModel.ShowSupportTools(configuration));
        Assert.False(NavigationModel.ShowSupportTools(null));
    }

    // ---- helpers -------------------------------------------------------

    private static IEnumerable<NavTab> AllTabs() =>
        NavigationModel.Groups.SelectMany(group => group.Items).SelectMany(item => item.Tabs);

    private static string Source(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "CampusGuard.slnx")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return File.ReadAllText(Path.Combine([dir!.FullName, .. parts]));
    }

    private static string[] Describe(IReadOnlyList<MenuGroup> menu) =>
        menu.SelectMany(group => new[] { group.Label }.Concat(group.Items.Select(item =>
            $"  {item.Label} -> {item.Href} [{string.Join(", ", item.Tabs.Select(tab => $"{tab.Label}={tab.Href}"))}]")))
            .ToArray();

    private static string[] Describe(SectionView section) =>
        section.Tabs.Select(tab => $"{tab.Label}={tab.Href}{(tab.Active ? "*" : "")}").ToArray();

    /// <summary>Every <c>@page</c> route of the Web assembly and the component that owns it.</summary>
    private static Dictionary<string, Type> PageRoutes()
    {
        var routes = new Dictionary<string, Type>(StringComparer.Ordinal);

        foreach (Type type in typeof(NavigationModel).Assembly.GetTypes())
        {
            if (!typeof(IComponent).IsAssignableFrom(type)) continue;

            foreach (var route in type.GetCustomAttributes<RouteAttribute>(inherit: false))
                routes.Add(route.Template, type);
        }

        Assert.NotEmpty(routes);
        return routes;
    }

    /// <summary>The roles a page's own <c>[Authorize]</c> lets in (none or no Roles = all three).</summary>
    private static string[] AuthorizeRoles(Type page)
    {
        Assert.Empty(page.GetCustomAttributes<AllowAnonymousAttribute>(inherit: true));

        IEnumerable<string> allowed = AllRoles;
        foreach (var authorize in page.GetCustomAttributes<AuthorizeAttribute>(inherit: true))
        {
            Assert.True(string.IsNullOrEmpty(authorize.Policy), $"{page.Name} uses a policy; teach this test about it.");
            if (string.IsNullOrWhiteSpace(authorize.Roles)) continue;

            var roles = authorize.Roles.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            allowed = allowed.Intersect(roles, StringComparer.Ordinal);
        }

        return allowed.OrderBy(role => role, StringComparer.Ordinal).ToArray();
    }
}
