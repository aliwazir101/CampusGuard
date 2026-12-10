using System.Security.Claims;
using CampusGuard.Core.Application.Common;

namespace CampusGuard.Web.Navigation;

/// <summary>One page of the dashboard, shown as a tab of its menu item.</summary>
/// <param name="Label">The plain name on the tab.</param>
/// <param name="Route">The page's own <c>@page</c> route. UI-1 never changes it.</param>
/// <param name="PageRoles">
/// The roles the page itself lets in, copied from its <c>[Authorize]</c>
/// attribute (none = every signed-in role). A test compares the two.
/// </param>
public sealed record NavTab(string Label, string Route, IReadOnlyList<string> PageRoles)
{
    /// <summary>Roles that get no link to this tab although the page would let them in.</summary>
    public IReadOnlyList<string> HiddenFor { get; init; } = [];

    /// <summary>A support tool: linked only while <c>Ui:ShowSupportTools</c> is true.</summary>
    public bool SupportTool { get; init; }

    /// <summary>
    /// An earlier name of this page in the menu (before UI-1, or a later rename).
    /// The palette shows it and still finds the page by it.
    /// </summary>
    public string FormerName { get; init; } = "";

    /// <summary>The two-key shortcut ("g p"), or empty.</summary>
    public string Shortcut { get; init; } = "";
}

/// <summary>One line of the sidebar. Its pages are its tabs.</summary>
public sealed record NavItem(string Id, string Label, string Icon, IReadOnlyList<NavTab> Tabs);

/// <summary>A group of the sidebar and the roles that get it in their menu.</summary>
public sealed record NavGroup(string Label, IReadOnlyList<string> MenuRoles, IReadOnlyList<NavItem> Items);

/// <summary>Where a path sits in the menu.</summary>
public sealed record NavMatch(NavGroup Group, NavItem Item, NavTab Tab);

/// <summary>A tab as one user sees it.</summary>
public sealed record MenuTab(string Label, string Href, bool Active);

/// <summary>A sidebar line as one user sees it. It links to the first tab the user may open.</summary>
public sealed record MenuItem(string Id, string Label, string Icon, string Href, bool Active, IReadOnlyList<MenuTab> Tabs);

/// <summary>A sidebar group as one user sees it.</summary>
public sealed record MenuGroup(string Label, IReadOnlyList<MenuItem> Items);

/// <summary>The tab strip above a page: the section's name and the tabs the user may open.</summary>
public sealed record SectionView(string Title, IReadOnlyList<MenuTab> Tabs);

/// <summary>One line of the command palette.</summary>
public sealed record NavCommand(string Title, string Detail, string Href, string Icon, string Shortcut);

/// <summary>UI-4: the answer to a user a page refused (see <see cref="NavigationModel.AnswerWhenRefused"/>).</summary>
public enum RefusedAnswer
{
    /// <summary>Nobody is signed in: the sign-in page.</summary>
    SignIn,

    /// <summary>An Operator or a Viewer asked for Overview: Live, with nothing drawn in between.</summary>
    Live,

    /// <summary>Signed in, but the role does not include the page: "You do not have access to this page".</summary>
    NoAccess
}

/// <summary>
/// UI-1: the whole menu in one place. The sidebar, the tab strip and the
/// command palette read it, and every "who sees what" rule of the shell lives
/// here, so it can be tested without rendering anything.
/// <para>
/// Three kinds of rule. Page permission (<see cref="NavTab.PageRoles"/>) is
/// what the page itself enforces. Menu-only limits are narrower: the Setup
/// group is in the Administrator's menu only, Cards &amp; tags has no link for
/// a Viewer, and the ANPR support tools have no link unless
/// <c>Ui:ShowSupportTools</c> is true. The tab strip follows page permission
/// (an Operator on System health still gets the Logs tab), except for the
/// two per-tab limits. None of this protects a page: the pages and the
/// server do that.
/// </para>
/// </summary>
public static class NavigationModel
{
    /// <summary>Configuration key, default false: link the ANPR support tools.</summary>
    public const string SupportToolsKey = "Ui:ShowSupportTools";

    /// <summary>Overview: the Administrator's first page.</summary>
    public const string HomeRoute = "/";

    /// <summary>Live (UI-4): every role may open it; the first page of an Operator and a Viewer.</summary>
    public const string LiveRoute = "/live";

    /// <summary>The "You do not have access to this page" view (not in the menu).</summary>
    public const string NoAccessRoute = "/no-access";

    /// <summary>"Go to the first page": Overview for an Administrator, Live for the others.</summary>
    public const string FirstPageShortcut = "g h";
    public const string AlertsRoute = "/alerts";
    public const string ChangePasswordRoute = "/change-password";

    /// <summary>The menu item that carries the open-alert badge.</summary>
    public const string AlertsItemId = "alerts";

    private static readonly IReadOnlyList<string> Everyone =
        [AccessControl.Admin, AccessControl.Operator, AccessControl.Viewer];

    private static readonly IReadOnlyList<string> AdminAndOperator =
        [AccessControl.Admin, AccessControl.Operator];

    private static readonly IReadOnlyList<string> AdminOnly = [AccessControl.Admin];

    private static readonly IReadOnlyList<string> ViewerOnly = [AccessControl.Viewer];

    /// <summary>The menu: groups, items and tabs, in display order.</summary>
    public static IReadOnlyList<NavGroup> Groups { get; } =
    [
        new("Daily work", Everyone,
        [
            // UI-4: the old first page is two pages. Overview is the Administrator's;
            // Live is for every role, and the first item of an Operator and a Viewer.
            new("home", "Overview", "M3 3h7v7H3zM14 3h7v7h-7zM3 14h7v7H3zM14 14h7v7h-7z",
            [
                new("Overview", HomeRoute, AdminOnly) { FormerName = "Dashboard", Shortcut = FirstPageShortcut }
            ]),
            new("live", "Live", "M3 7h12v10H3zM15 10l6-3v10l-6-3",
            [
                new("Live", LiveRoute, Everyone) { Shortcut = "g l" }
            ]),
            new("activity", "All activity", "M8 6h13M8 12h13M8 18h13M3 6h.01M3 12h.01M3 18h.01",
            [
                // UI-2: both streams on one page, first, so the menu item opens it.
                // UI-4b: "Live view" became "Latest records" (the menu has Live); the palette keeps the old name.
                new("Latest records", "/activity", Everyone) { FormerName = "Live view" },
                new("Entry and exit", "/entry-exit", Everyone) { FormerName = "Live Entry / Exit" },
                new("Camera sightings", "/camera-matches", Everyone) { FormerName = "Camera Matches" }
            ]),
            new(AlertsItemId, "Alerts", "M18 8a6 6 0 0 0-12 0c0 7-3 9-3 9h18s-3-2-3-9M13.7 21a2 2 0 0 1-3.4 0",
            [
                new("Open alerts", AlertsRoute, AdminAndOperator) { FormerName = "Alerts" },
                new("Unknown faces", "/unknowns", Everyone) { FormerName = "Unknown Persons" },
                new("Incidents", "/incidents", Everyone) { FormerName = "Incidents" }
            ]),
            new("visitors", "Visitors", "M9 4a4 4 0 1 1 0 8a4 4 0 1 1 0-8M2 21v-2a5 5 0 0 1 5-5h4a5 5 0 0 1 5 5v2M18 8h4M20 6v4",
            [
                new("Visitors", "/visitors", Everyone) { FormerName = "Visitors" }
            ])
        ]),
        new("Records", Everyone,
        [
            new("people", "People & vehicles", "M12 4a4 4 0 1 1 0 8a4 4 0 1 1 0-8M4 21a8 8 0 0 1 16 0",
            [
                new("People", "/persons", Everyone) { FormerName = "People Directory", Shortcut = "g p" },
                new("Vehicles", "/vehicles", Everyone) { FormerName = "Vehicles / ANPR", Shortcut = "g v" },
                new("Cards & tags", "/credentials", Everyone) { FormerName = "Credentials", HiddenFor = ViewerOnly }
            ]),
            new("reports", "Reports", "M5 3h10l4 4v14H5zM14 3v5h5M8 13h8M8 17h6",
            [
                new("Attendance", "/attendance", Everyone) { FormerName = "Attendance", Shortcut = "g a" },
                new("Daily reports", "/reports", Everyone) { FormerName = "Reports", Shortcut = "g r" },
                new("Trends", "/analytics", Everyone) { FormerName = "Analytics" }
            ])
        ]),
        new("Setup", AdminOnly,
        [
            new("cameras", "Cameras & devices", "M3 4h18v14H3zM8 22h8M12 18v4",
            [
                new("Cameras & devices", "/cameras", AdminOnly) { FormerName = "Cameras & Devices", Shortcut = "g c" }
            ]),
            new("rules", "Access rules", "M12 3 4 7v5c0 5 3.4 8.5 8 10 4.6-1.5 8-5 8-10V7l-8-4ZM9 12l2 2 4-5",
            [
                new("Access profiles", "/access-profiles", AdminOnly) { FormerName = "Access Profiles" },
                new("Restricted areas", "/restricted-areas", AdminOnly) { FormerName = "Restricted Areas" }
            ]),
            new("users", "Users & roles", "M9 3a4 4 0 1 1 0 8a4 4 0 1 1 0-8M2 21v-2a5 5 0 0 1 5-5h4a5 5 0 0 1 5 5v2M17 11h5M19.5 8.5v5",
            [
                new("Users & roles", "/users", AdminOnly) { FormerName = "Users & Roles", Shortcut = "g u" }
            ]),
            new("system", "System", "M3 12h4l2-5 4 10 2-5h6",
            [
                new("Health", "/system-health", Everyone) { FormerName = "System Health" },
                new("Logs", "/system-logs", AdminAndOperator) { FormerName = "System Logs" },
                new("Audit log", "/audit", AdminOnly) { FormerName = "Audit Logs" },
                new("ANPR dataset", "/anpr-dataset", AdminOnly) { FormerName = "ANPR Dataset Review", SupportTool = true },
                new("ANPR readiness", "/anpr-readiness", AdminOnly) { FormerName = "ANPR Readiness", SupportTool = true }
            ])
        ])
    ];

    // ---- who is asking -------------------------------------------------

    /// <summary>
    /// The menu role of a signed-in user. Anything that is neither Admin nor
    /// Operator gets the Viewer's menu (the smallest one).
    /// </summary>
    public static string RoleOf(ClaimsPrincipal? user)
    {
        if (user == null) return AccessControl.Viewer;
        if (user.IsInRole(AccessControl.Admin)) return AccessControl.Admin;
        if (user.IsInRole(AccessControl.Operator)) return AccessControl.Operator;
        return AccessControl.Viewer;
    }

    public static string NormalizeRole(string? role)
    {
        if (AccessControl.IsAdmin(role)) return AccessControl.Admin;
        if (string.Equals(role, AccessControl.Operator, StringComparison.OrdinalIgnoreCase)) return AccessControl.Operator;
        return AccessControl.Viewer;
    }

    /// <summary>The role as the shell names it.</summary>
    public static string RoleLabel(string? role) => NormalizeRole(role) switch
    {
        AccessControl.Admin => "Administrator",
        AccessControl.Operator => "Operator",
        _ => "Viewer (view only)"
    };

    /// <summary><c>Ui:ShowSupportTools</c>; false unless the value is exactly "true".</summary>
    public static bool ShowSupportTools(IConfiguration? configuration) =>
        string.Equals(configuration?[SupportToolsKey], "true", StringComparison.OrdinalIgnoreCase);

    // ---- what one user sees --------------------------------------------

    /// <summary>
    /// The sidebar for a role. An item links to the first tab the user may
    /// see; an item without one is left out, and so is a group without items.
    /// </summary>
    public static IReadOnlyList<MenuGroup> Menu(string? role, bool supportTools, string? currentPath = null)
    {
        string r = NormalizeRole(role);
        string? key = currentPath == null ? null : PathKey(currentPath);
        var groups = new List<MenuGroup>();

        foreach (var group in Groups)
        {
            var items = new List<MenuItem>();

            foreach (var item in group.Items)
            {
                var tabs = item.Tabs
                    .Where(tab => InMenu(group, tab, r, supportTools))
                    .Select(tab => new MenuTab(tab.Label, tab.Route, key != null && Covers(tab.Route, key)))
                    .ToList();

                if (tabs.Count == 0) continue;

                // Active for ANY of its pages, also one this menu does not link.
                bool active = key != null && item.Tabs.Any(tab => Covers(tab.Route, key));
                items.Add(new MenuItem(item.Id, item.Label, item.Icon, tabs[0].Href, active, tabs));
            }

            if (items.Count > 0)
                groups.Add(new MenuGroup(group.Label, items));
        }

        return groups;
    }

    /// <summary>
    /// The tab strip for the current page, or null when there is nothing to
    /// choose: a path outside the menu (sign-in, change password, not found),
    /// or fewer than two tabs this user may open.
    /// </summary>
    public static SectionView? Section(string? currentPath, string? role, bool supportTools)
    {
        if (currentPath == null) return null;

        var match = Match(currentPath);
        if (match == null) return null;

        string r = NormalizeRole(role);
        var tabs = match.Item.Tabs
            .Where(tab => InTabStrip(tab, r, supportTools))
            .Select(tab => new MenuTab(tab.Label, tab.Route, ReferenceEquals(tab, match.Tab)))
            .ToList();

        return tabs.Count < 2 ? null : new SectionView(match.Item.Label, tabs);
    }

    /// <summary>The command palette for a role: one line per tab of its menu, then the account line.</summary>
    public static IReadOnlyList<NavCommand> Commands(string? role, bool supportTools)
    {
        string r = NormalizeRole(role);
        var commands = new List<NavCommand>();

        foreach (var group in Groups)
        {
            foreach (var item in group.Items)
            {
                var tabs = item.Tabs.Where(tab => InMenu(group, tab, r, supportTools)).ToList();
                string itemLabel = item.Label;

                foreach (var tab in tabs)
                {
                    string title = item.Tabs.Count == 1
                        ? $"Go to {itemLabel}"
                        : $"Go to {itemLabel} › {tab.Label}";
                    string place = item.Tabs.Count == 1 ? itemLabel : tab.Label;
                    string detail = tab.FormerName.Length > 0 &&
                                    !string.Equals(tab.FormerName, place, StringComparison.OrdinalIgnoreCase)
                        ? $"{group.Label} · was {tab.FormerName}"
                        : group.Label;

                    commands.Add(new NavCommand(title, detail, tab.Route, item.Icon, tab.Shortcut));
                }
            }
        }

        commands.Add(new NavCommand("Change password", "Your account", ChangePasswordRoute,
            "M4 11h16v10H4zM8 11V7a4 4 0 0 1 8 0v4", "g s"));
        return commands;
    }

    /// <summary>
    /// The palette's filter: every word typed must be in the line's name or in
    /// its second line (group and former name, so an old menu name still finds
    /// its page). An empty query keeps the whole list, in menu order.
    /// </summary>
    public static IReadOnlyList<NavCommand> FindCommands(IReadOnlyList<NavCommand> commands, string? query)
    {
        string[] words = (query ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words.Length == 0) return commands;

        return commands
            .Where(command => words.All(word =>
                command.Title.Contains(word, StringComparison.OrdinalIgnoreCase) ||
                command.Detail.Contains(word, StringComparison.OrdinalIgnoreCase)))
            .ToList();
    }

    /// <summary>
    /// Where a two-key shortcut leads for this role, or null when it has no such line.
    /// <see cref="FirstPageShortcut"/> always leads to the role's first page.
    /// </summary>
    public static string? ShortcutTarget(string? shortcut, string? role, bool supportTools)
    {
        if (string.IsNullOrWhiteSpace(shortcut)) return null;

        if (string.Equals(shortcut.Trim(), FirstPageShortcut, StringComparison.OrdinalIgnoreCase))
            return LandingRoute(role);

        return Commands(role, supportTools)
            .FirstOrDefault(command => string.Equals(command.Shortcut, shortcut.Trim(), StringComparison.OrdinalIgnoreCase))
            ?.Href;
    }

    /// <summary>The first page of a role: Overview for an Administrator, Live for an Operator and a Viewer.</summary>
    public static string LandingRoute(string? role) =>
        NormalizeRole(role) == AccessControl.Admin ? HomeRoute : LiveRoute;

    /// <summary>
    /// UI-4: a signed-in user who is not an Administrator and asks for Overview
    /// gets Live instead. Returns the address to send them to, or null when the
    /// request stays as it is (another page, an Administrator, nobody signed in).
    /// </summary>
    public static string? RedirectFor(string? path, ClaimsPrincipal? user)
    {
        if (user?.Identity?.IsAuthenticated != true) return null;
        if (PathKey(path).Length != 0) return null;
        return RoleOf(user) == AccessControl.Admin ? null : LiveRoute;
    }

    /// <summary>
    /// UI-4: what the app answers when a page refuses the current user. Sign-in
    /// is only for someone who is not signed in; a signed-in account whose role
    /// does not include the page is told so (the "no access" view), except on
    /// Overview, where an Operator or a Viewer is simply taken to Live.
    /// </summary>
    public static RefusedAnswer AnswerWhenRefused(string? path, ClaimsPrincipal? user)
    {
        if (user?.Identity?.IsAuthenticated != true) return RefusedAnswer.SignIn;
        return RedirectFor(path, user) != null ? RefusedAnswer.Live : RefusedAnswer.NoAccess;
    }

    /// <summary>The Alerts menu item for this role (its link is the first Alerts tab the role may see), or null.</summary>
    public static MenuItem? AlertsItem(string? role, bool supportTools) =>
        Menu(role, supportTools).SelectMany(group => group.Items).FirstOrDefault(item => item.Id == AlertsItemId);

    /// <summary>Page permission: may this role open the page at <paramref name="route"/>?</summary>
    public static bool CanOpen(string route, string? role)
    {
        var match = Match(route);
        return match != null && match.Tab.PageRoles.Contains(NormalizeRole(role));
    }

    // ---- paths ---------------------------------------------------------

    /// <summary>The menu place of a path. Query strings, fragments and sub-paths belong to their page.</summary>
    public static NavMatch? Match(string? path)
    {
        if (path == null) return null;
        string key = PathKey(path);

        foreach (var group in Groups)
            foreach (var item in group.Items)
                foreach (var tab in item.Tabs)
                    if (Covers(tab.Route, key))
                        return new NavMatch(group, item, tab);

        return null;
    }

    /// <summary>A path or absolute URL without query, fragment and outer slashes ("" = home).</summary>
    public static string PathKey(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";

        string value = path.Trim();
        if (Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            value = uri.AbsolutePath;
        }

        int cut = value.IndexOfAny(['?', '#']);
        if (cut >= 0) value = value[..cut];
        return value.Trim('/');
    }

    private static bool Covers(string route, string key)
    {
        string own = route.Trim('/');
        if (own.Length == 0) return key.Length == 0;

        return key.Equals(own, StringComparison.OrdinalIgnoreCase) ||
               key.StartsWith(own + "/", StringComparison.OrdinalIgnoreCase);
    }

    // ---- the rules -----------------------------------------------------

    /// <summary>Tab strip: page permission, minus the two per-tab limits.</summary>
    private static bool InTabStrip(NavTab tab, string role, bool supportTools) =>
        tab.PageRoles.Contains(role) &&
        !tab.HiddenFor.Contains(role) &&
        (!tab.SupportTool || supportTools);

    /// <summary>Sidebar and palette: the tab-strip rule, and the group must be in the role's menu.</summary>
    private static bool InMenu(NavGroup group, NavTab tab, string role, bool supportTools) =>
        group.MenuRoles.Contains(role) && InTabStrip(tab, role, supportTools);
}
