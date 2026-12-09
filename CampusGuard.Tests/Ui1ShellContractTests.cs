using System.Text.RegularExpressions;

namespace CampusGuard.Tests;

/// <summary>
/// UI-1: source contracts of the new shell. The gate PCs run on a LAN without
/// internet, so nothing may be loaded from another host; the shell stylesheet
/// loads last; fonts are served from wwwroot with their licences.
/// </summary>
public class Ui1ShellContractTests
{
    private const string ShellSheet = "campusguard-ui1-shell.css";

    // ---- stylesheet and tokens -----------------------------------------

    [Fact]
    public void App_LoadsTheShellStylesheetOnce_AfterEveryOtherStylesheet()
    {
        string app = ReadSource("CampusGuard.Web", "Components", "App.razor");
        var sheets = Regex.Matches(app, @"<link\s+rel=""stylesheet""\s+href=""([^""]+)""")
            .Select(match => match.Groups[1].Value)
            .ToList();

        Assert.Single(sheets, sheet => sheet.Contains(ShellSheet, StringComparison.Ordinal));
        Assert.Contains(ShellSheet, sheets[^1]);
        Assert.True(app.IndexOf(ShellSheet, StringComparison.Ordinal) > app.IndexOf("<HeadOutlet />", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("--ui-shell", "#0F172A")]
    [InlineData("--ui-shell-hover", "#1E293B")]
    [InlineData("--ui-shell-text", "#CBD5E1")]
    [InlineData("--ui-shell-label", "#94A3B8")]
    [InlineData("--ui-shell-marker", "#60A5FA")]
    [InlineData("--ui-ground", "#F4F6F8")]
    [InlineData("--ui-card", "#FFFFFF")]
    [InlineData("--ui-border", "#E2E8F0")]
    [InlineData("--ui-text", "#0F172A")]
    [InlineData("--ui-text-2", "#475569")]
    [InlineData("--ui-action", "#1D4ED8")]
    [InlineData("--ui-critical", "#B91C1C")]
    [InlineData("--ui-review", "#B45309")]
    [InlineData("--ui-device", "#334155")]
    [InlineData("--ui-ok", "#15803D")]
    public void Tokens_AreTheApprovedPalette(string token, string value)
    {
        string css = ReadSource("CampusGuard.Web", "wwwroot", "css", ShellSheet);
        int rootStart = css.IndexOf(":root {", StringComparison.Ordinal);
        Assert.True(rootStart >= 0);
        string root = css[rootStart..css.IndexOf('}', rootStart)];

        Assert.Matches($@"{Regex.Escape(token)}:\s*{Regex.Escape(value)};", root);
    }

    [Fact]
    public void ShellRules_AreScopedToShellClasses()
    {
        // After the tokens, every rule is a shell rule: its selector names a
        // "ui1-" class. A bare "h1 {" or ".card {" here would restyle pages.
        string css = StripComments(ReadSource("CampusGuard.Web", "wwwroot", "css", ShellSheet));
        css = Regex.Replace(css, @"@font-face\s*\{[^}]*\}", "");
        int rules = 0;

        foreach (Match rule in Regex.Matches(css, @"(?<selector>[^{}@]+)\{[^{}]*\}"))
        {
            // The two token blocks are the only rules without a shell class.
            string selector = rule.Groups["selector"].Value.Trim();
            if (selector is ":root" or "html[data-theme=\"dark\"]")
                continue;

            rules++;
            foreach (string part in selector.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                Assert.True(part.Contains(".ui1-", StringComparison.Ordinal), $"Not a shell selector: {part}");
        }

        Assert.True(rules > 20, "The shell rules were not found.");
    }

    // ---- the sidebar ---------------------------------------------------

    [Fact]
    public void Sidebar_DrawsTheModel_AndDecidesNothingItself()
    {
        string nav = ReadSource("CampusGuard.Web", "Components", "Layout", "NavMenu.razor");

        Assert.Contains("NavigationModel.RoleOf(auth.User)", nav);
        Assert.Contains("NavigationModel.Menu(role, _supportTools, CurrentPath)", nav);
        Assert.Contains("NavigationModel.ShowSupportTools(Configuration)", nav);
        Assert.Contains("NavigationModel.RoleLabel(role)", nav);

        // No role checks and no page list in the markup: the only links are the
        // product name (home) and the model's items.
        Assert.DoesNotContain("IsInRole", nav);
        Assert.DoesNotContain("NavLink", nav);
        var links = Regex.Matches(nav, @"href=""([^""]*)""").Select(match => match.Groups[1].Value).ToList();
        Assert.Equal(new[] { "/", "@item.Href" }, links);
    }

    [Fact]
    public void Sidebar_IsBuiltFromRealLinksAndButtons_WithNamesForIconOnlyControls()
    {
        string nav = ReadSource("CampusGuard.Web", "Components", "Layout", "NavMenu.razor");

        Assert.DoesNotContain("@onclick", Regex.Replace(nav, @"<button[^>]*>", ""));  // clicks only on buttons
        Assert.Contains("<nav class=\"ui1-side-scroll\" aria-label=\"Main menu\">", nav);
        Assert.Contains("aria-current=\"@AriaCurrent(item)\"", nav);
        Assert.Contains("aria-label=\"Go to page\"", nav);
        Assert.Contains("Ctrl K", nav);
        Assert.Contains("OnOpenPalette", nav);
        Assert.Contains("aria-label=\"@(IsCollapsed ? \"Expand menu\" : \"Collapse menu\")\"", nav);
        Assert.Equal(Regex.Matches(nav, "<svg ").Count, Regex.Matches(nav, @"<svg [^>]*aria-hidden=""true""").Count);

        // No emoji or other pictographs: icons are inline stroke SVG.
        Assert.DoesNotContain(nav, c => c > 0x2000);
    }

    [Fact]
    public void Sidebar_ShowsTheSharedOpenAlertCount_OnTheAlertsItemOnly()
    {
        string nav = ReadSource("CampusGuard.Web", "Components", "Layout", "NavMenu.razor");
        string layout = ReadSource("CampusGuard.Web", "Components", "Layout", "MainLayout.razor");
        string alerts = ReadSource("CampusGuard.Web", "Components", "Pages", "Alerts.razor");

        Assert.Contains("@inject CampusGuard.Web.Services.OpenAlertCounter OpenAlerts", nav);
        Assert.Contains("item.Id == NavigationModel.AlertsItemId && openAlerts > 0", nav);  // hidden at zero
        Assert.Contains("OpenAlerts.Changed += OnOpenAlertsChanged", nav);

        // Refreshed by the layout: at the start, on navigation, by the 30 s
        // clock timer and by the drawer's refresh button.
        Assert.Equal(4, Regex.Matches(layout, @"OpenAlerts\.RefreshAsync\(\)").Count);
        Assert.Contains("TimeSpan.FromSeconds(30)", layout);

        // The Alerts page asks the service to recount after an acknowledgement
        // is saved. It hands over no list, and it loads the same window.
        Assert.Single(Regex.Matches(alerts, @"await OpenAlerts\.RefreshAsync\(\);"));
        Assert.True(
            alerts.IndexOf("await OpenAlerts.RefreshAsync();", StringComparison.Ordinal) >
            alerts.IndexOf("new AcknowledgeAlertCommand(", StringComparison.Ordinal));
        Assert.Equal(2, Regex.Matches(alerts, @"new GetRecentAlertsQuery\(100, ").Count);
        Assert.Equal(100, CampusGuard.Web.Services.OpenAlertCounter.Window);
    }

    [Fact]
    public void ShellClasses_AvoidTheWordsOlderSheetsRepaint()
    {
        // The older global sheets match class names by substring and paint
        // them with !important ("active" -> green, "critical" -> red ...).
        // A shell class that contains one of these words would change colour.
        string[] repainted =
        [
            "active", "success", "online", "operational", "danger", "critical", "denied",
            "blacklist", "warning", "review", "amber", "info", "normal", "vip", "purple",
            "sidebar", "nav", "brand", "top", "header", "breadcrumb", "search", "profile",
            "panel", "layout", "main", "section", "title", "name", "meta", "caption",
            "summary", "stat", "metric", "kpi", "primary", "secondary", "outline", "filter",
            "person", "identity", "helper", "eyebrow", "description", "subject", "spinner",
            "-badge", "-pill", "-chip", "-card", "-table", "-modal", "-drawer", "-backdrop",
            "-popover", "-empty", "-loading"
        ];

        string css = StripComments(ReadSource("CampusGuard.Web", "wwwroot", "css", ShellSheet));
        var classes = Regex.Matches(css, @"\.((ui1|is)-[a-z0-9-]+)").Select(match => match.Groups[1].Value).Distinct().ToList();

        Assert.NotEmpty(classes);
        foreach (string name in classes)
            foreach (string word in repainted)
                Assert.False(name.Contains(word, StringComparison.Ordinal), $"The class \"{name}\" contains \"{word}\".");
    }

    // ---- the top bar and the alert drawer ------------------------------

    [Fact]
    public void TopBar_KeepsEveryFunction()
    {
        string bar = TopBar();

        Assert.Contains("@onclick=\"ToggleSidebar\"", bar);                                 // menu button
        Assert.Contains("placeholder=\"Search people, vehicles, alerts or devices\"", bar);  // search
        Assert.Contains("GoToResult(hit)", bar);
        Assert.Contains("href=\"system-health\"", bar);                                      // system state link
        Assert.Contains("@SystemStatusLabel", bar);
        Assert.Contains("@onclick=\"ToggleThemeAsync\"", bar);                               // theme switch
        Assert.Contains("@onclick=\"ToggleThreatPanel\"", bar);                              // alert drawer
        Assert.Contains("aria-controls=\"threat-log-panel\"", bar);
        Assert.Contains("@onclick=\"ToggleProfileMenu\"", bar);                              // account menu
        Assert.Contains("href=\"change-password\"", bar);
        Assert.Contains("<form action=\"/logout\" method=\"post\"", bar);
        Assert.Contains("<AntiforgeryToken />", bar);
        Assert.Contains("Sign out", bar);
    }

    [Fact]
    public void TopBar_HasNoBreadcrumb_AndNoRoleChecksOfItsOwn()
    {
        string layout = ReadSource("CampusGuard.Web", "Components", "Layout", "MainLayout.razor");

        // The tab strip names the section; a breadcrumb would only repeat it.
        Assert.DoesNotContain("breadcrumb", layout, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("<header class=\"ui1-bar\">", layout);

        // Roles: the model's words and the model's rules.
        Assert.DoesNotContain("IsInRole", layout);
        Assert.Contains("NavigationModel.RoleLabel(NavigationModel.RoleOf(context.User))", layout);
        foreach (string file in Directory.EnumerateFiles(Path.Combine(RepoRoot(), "CampusGuard.Web", "Components", "Layout"), "*.razor"))
            Assert.DoesNotContain("IsInRole", File.ReadAllText(file));
    }

    [Fact]
    public void TopBar_IsBuiltFromRealLinksAndButtons_WithNamesForIconOnlyControls()
    {
        string bar = TopBar();

        // Every button says what it does: words inside it, or an aria-label.
        var buttons = Regex.Matches(bar, @"<button\b[^>]*>").Select(match => match.Value).ToList();
        Assert.True(buttons.Count >= 7);
        foreach (string button in buttons.Where(button => !button.Contains("aria-label=")))
            Assert.True(button.Contains("ui1-bar-find-row") || button.Contains("ui1-bar-pop-item"), $"A button without a name: {button}");

        Assert.Equal(Regex.Matches(bar, "<svg ").Count, Regex.Matches(bar, @"<svg [^>]*aria-hidden=""true""").Count);
        Assert.DoesNotContain("@onclick", Regex.Replace(bar, @"<button\b[^>]*>", ""));  // clicks only on buttons
        Assert.DoesNotContain(bar.Replace("\u00B7", ""), c => c > 0x2000);              // no emoji; the date keeps its middle dot
    }

    [Fact]
    public void Bell_ShowsTheSharedOpenAlertCount_NotTheActivityList()
    {
        string layout = ReadSource("CampusGuard.Web", "Components", "Layout", "MainLayout.razor");
        string bar = TopBar();

        Assert.Contains("@if (OpenAlerts.Count > 0)", bar);            // hidden at zero and without a number
        Assert.Contains("<span class=\"ui1-bar-count\" aria-hidden=\"true\">@OpenAlerts.Count</span>", bar);
        Assert.DoesNotContain("_recentAlerts", bar);
        Assert.Contains("OpenAlerts.Changed += OnOpenAlertsChanged", layout);
        Assert.Contains("OpenAlerts.Changed -= OnOpenAlertsChanged", layout);

        // On the first page the bell leads to the account's first Alerts page.
        Assert.Contains("NavigationManager.NavigateTo(AlertsHref);", layout);
        Assert.Contains("NavigationModel.AlertsItem(_role, NavigationModel.ShowSupportTools(Configuration))?.Href", layout);
        Assert.Contains("_role = user.Role;", layout);                 // the role as the database holds it
    }

    [Fact]
    public void Drawer_SaysWhatTheNumberCounts_ThenListsRecentActivity()
    {
        string layout = ReadSource("CampusGuard.Web", "Components", "Layout", "MainLayout.razor");
        int drawer = layout.IndexOf("<aside id=\"threat-log-panel\"", StringComparison.Ordinal);
        string body = layout[drawer..layout.IndexOf("</aside>", drawer, StringComparison.Ordinal)];

        int open = body.IndexOf("@if (OpenAlerts.Count is int openAlerts)", StringComparison.Ordinal);
        int link = body.IndexOf("href=\"@NavigationModel.AlertsRoute\"", StringComparison.Ordinal);
        int count = body.IndexOf("@OpenAlertsText(openAlerts)", StringComparison.Ordinal);
        int heading = body.IndexOf(">Recent activity</div>", StringComparison.Ordinal);
        int list = body.IndexOf("@foreach (var alert in _recentAlerts)", StringComparison.Ordinal);
        Assert.True(open > 0 && link > open && count > link && heading > count && list > heading);

        Assert.Contains("Go to Alerts &rsaquo; Open alerts", body);
        Assert.Contains("href=\"@AlertsHref\"", body);                 // a Viewer: the first Alerts page it may open
        Assert.DoesNotContain("Recent Alerts", body);
        Assert.DoesNotContain("href=\"alerts\"", layout);
    }

    private static string TopBar()
    {
        string layout = ReadSource("CampusGuard.Web", "Components", "Layout", "MainLayout.razor");
        int start = layout.IndexOf("<header class=\"ui1-bar\">", StringComparison.Ordinal);
        int end = layout.IndexOf("</header>", StringComparison.Ordinal);
        Assert.True(start > 0 && end > start);
        return layout[start..end];
    }

    // ---- "Go to page" (the command palette) ----------------------------

    [Fact]
    public void Palette_ListsTheModelsCommands_AndHasNoListOfItsOwn()
    {
        string palette = ReadSource("CampusGuard.Web", "Components", "Common", "CommandPalette.razor");

        Assert.Contains("NavigationModel.FindCommands(NavigationModel.Commands(_role, _supportTools), _query)", palette);
        Assert.Contains("NavigationModel.ShortcutTarget(key, _role, _supportTools)", palette);
        Assert.Contains("NavigationModel.RoleOf((await AuthenticationState).User)", palette);
        Assert.Contains("href=\"@command.Href\"", palette);

        // The old list, its jargon and its broken icon bytes are gone; icons are
        // the model's stroke paths. Nothing outside ASCII is left in the file.
        Assert.DoesNotContain("new() { Title", palette);
        Assert.DoesNotContain("Forensic", palette);
        Assert.DoesNotContain("Route = \"/", palette);
        Assert.DoesNotContain("IsInRole", palette);
        Assert.DoesNotContain(palette, c => c > 127);
        Assert.Contains("<path d=\"@command.Icon\"></path>", palette);
    }

    [Fact]
    public void Palette_IsADialogWithAListOfRealLinks_StyledByTheShellSheet()
    {
        string palette = ReadSource("CampusGuard.Web", "Components", "Common", "CommandPalette.razor");

        Assert.Contains("role=\"dialog\" aria-modal=\"true\" aria-label=\"Go to page\"", palette);
        Assert.Contains("role=\"combobox\"", palette);
        Assert.Contains("aria-activedescendant=\"@ActiveId(commands)\"", palette);
        Assert.Contains("role=\"listbox\"", palette);
        Assert.Contains("<a class=\"ui1-palette-row", palette);
        Assert.Contains("role=\"option\" aria-selected=", palette);
        Assert.DoesNotContain("@onclick", Regex.Replace(palette, @"<button\b[^>]*>", ""));  // clicks only on buttons
        Assert.Equal(Regex.Matches(palette, "<svg ").Count, Regex.Matches(palette, @"<svg [^>]*aria-hidden=""true""").Count);

        // No inline styles and none of the older modal classes: the look is in the shell sheet.
        Assert.DoesNotContain("style=", palette);
        Assert.DoesNotContain("cg-modal", palette);

        // Still opened the same two ways, and its browser reference is released.
        Assert.Equal(2, Regex.Matches(palette, @"\[JSInvokable\]").Count);
        Assert.Contains("public Task OpenPalette()", palette);
        Assert.Contains("public void HandleGlobalShortcut(string key)", palette);
        Assert.Contains("_self?.Dispose();", palette);
        Assert.Contains("_palette?.OpenPalette()", ReadSource("CampusGuard.Web", "Components", "Layout", "MainLayout.razor"));
    }

    [Fact]
    public void Palette_ShortcutLetters_AreTheOnesThePageListensFor()
    {
        // App.razor forwards "g" + one of these letters; a model shortcut with
        // another letter would never arrive.
        string app = ReadSource("CampusGuard.Web", "Components", "App.razor");
        var listened = Regex.Match(app, @"if \(\[([^\]]+)\]\.includes\(key\)\)").Groups[1].Value
            .Split(',', StringSplitOptions.TrimEntries)
            .Select(letter => letter.Trim('"'))
            .ToList();
        Assert.NotEmpty(listened);

        var used = CampusGuard.Web.Navigation.NavigationModel
            .Commands(CampusGuard.Core.Application.Common.AccessControl.Admin, supportTools: true)
            .Where(command => command.Shortcut.Length > 0)
            .Select(command => command.Shortcut)
            .ToList();
        Assert.Equal(8, used.Count);
        Assert.All(used, shortcut => Assert.Matches("^g [a-z]$", shortcut));
        Assert.Equal(listened.Order(), used.Select(shortcut => shortcut[2..]).Order());
    }

    // ---- fonts and the offline rule ------------------------------------

    [Fact]
    public void Fonts_AreServedFromWwwroot_WithSwapAndTheirLicences()
    {
        string css = ReadSource("CampusGuard.Web", "wwwroot", "css", ShellSheet);
        var faces = Regex.Matches(css, @"@font-face\s*\{(?<body>[^}]*)\}").Select(match => match.Groups["body"].Value).ToList();

        Assert.Equal(3, faces.Count);
        foreach (string family in new[] { "Inter", "Space Grotesk", "Outfit" })
            Assert.Single(faces, face => face.Contains($"font-family: \"{family}\"", StringComparison.Ordinal));

        string fonts = Path.Combine(RepoRoot(), "CampusGuard.Web", "wwwroot", "fonts");
        foreach (string face in faces)
        {
            Assert.Contains("font-display: swap", face);

            var url = Regex.Match(face, @"url\(""\.\./fonts/(?<file>[a-z0-9-]+\.woff2)""\)");
            Assert.True(url.Success, "A font must come from ../fonts/ as .woff2.");

            string file = Path.Combine(fonts, url.Groups["file"].Value);
            Assert.True(File.Exists(file), $"Font file is missing: {file}");
            using var stream = File.OpenRead(file);
            byte[] magic = new byte[4];
            Assert.Equal(4, stream.Read(magic, 0, 4));
            Assert.Equal("wOF2", System.Text.Encoding.ASCII.GetString(magic));
        }

        foreach (string licence in new[] { "OFL-Inter.txt", "OFL-SpaceGrotesk.txt", "OFL-Outfit.txt" })
        {
            string text = File.ReadAllText(Path.Combine(fonts, licence));
            Assert.Contains("SIL Open Font License, Version 1.1", text);
            Assert.Contains("SIL OPEN FONT LICENSE Version 1.1", text);
        }
    }

    [Fact]
    public void WebSources_LoadNoFontStyleScriptOrImageFromAnotherHost()
    {
        string web = Path.Combine(RepoRoot(), "CampusGuard.Web");
        string[] extensions = [".razor", ".css", ".js", ".html", ".cshtml"];
        Regex[] loads =
        [
            new(@"@import\s+(url\(\s*)?['""]?\s*(https?:)?//", RegexOptions.IgnoreCase),
            new(@"url\(\s*['""]?\s*(https?:)?//", RegexOptions.IgnoreCase),
            new(@"<(link|script|img|iframe|source|video|audio|embed|object)\b[^>]*\b(href|src|data)\s*=\s*['""]\s*(https?:)?//", RegexOptions.IgnoreCase),
            new(@"\b(fetch|importScripts)\(\s*['""](https?:)?//", RegexOptions.IgnoreCase),
            new(@"\bimport\s*(\(\s*)?['""](https?:)?//", RegexOptions.IgnoreCase)
        ];

        var offenders = new List<string>();
        foreach (string file in Directory.EnumerateFiles(web, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(web, file).Replace('\\', '/');
            if (relative.StartsWith("bin/", StringComparison.Ordinal) ||
                relative.StartsWith("obj/", StringComparison.Ordinal) ||
                !extensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            // The vendored Bootstrap files name web addresses in comments only; its
            // scripts are not loaded by the app. Its stylesheets are still checked.
            if (relative.StartsWith("wwwroot/lib/", StringComparison.Ordinal) && !relative.EndsWith(".css", StringComparison.Ordinal))
                continue;

            string text = StripComments(File.ReadAllText(file));
            if (loads.Any(load => load.IsMatch(text)))
                offenders.Add(relative);
        }

        Assert.True(offenders.Count == 0, "Loaded from another host: " + string.Join(", ", offenders));
    }

    // ---- helpers -------------------------------------------------------

    private static string StripComments(string text) =>
        Regex.Replace(text, @"/\*.*?\*/", "", RegexOptions.Singleline);

    private static string RepoRoot()
    {
        DirectoryInfo? current = new(AppContext.BaseDirectory);

        while (current is not null && !File.Exists(Path.Combine(current.FullName, "CampusGuard.slnx")))
            current = current.Parent;

        Assert.NotNull(current);
        return current!.FullName;
    }

    private static string ReadSource(params string[] parts)
    {
        string path = parts.Aggregate(RepoRoot(), Path.Combine);
        Assert.True(File.Exists(path), $"Expected source file was not found: {path}");
        return File.ReadAllText(path);
    }
}
