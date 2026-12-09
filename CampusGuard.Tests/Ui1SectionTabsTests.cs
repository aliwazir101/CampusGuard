using System.Security.Claims;
using System.Text.RegularExpressions;
using CampusGuard.Core.Application.Common;
using CampusGuard.Web.Components.Layout;
using CampusGuard.Web.Navigation;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CampusGuard.Tests;

/// <summary>
/// UI-1: the tab strip, rendered for real (static HTML). It draws what
/// NavigationModel.Section answers for the open page and the account's role,
/// and nothing where there is nothing to choose.
/// </summary>
public class Ui1SectionTabsTests
{
    [Theory]
    [InlineData(AccessControl.Admin, "incidents?alertId=5", "Alerts", "Open alerts|Unknown faces|Incidents", "Incidents")]
    [InlineData(AccessControl.Operator, "alerts", "Alerts", "Open alerts|Unknown faces|Incidents", "Open alerts")]
    [InlineData(AccessControl.Viewer, "unknowns", "Alerts", "Unknown faces|Incidents", "Unknown faces")]
    [InlineData(AccessControl.Admin, "vehicles", "People & vehicles", null, "Vehicles")]
    public async Task ASectionWithSeveralPages_ShowsItsNameAndItsTabs_WithTheOpenOneMarked(
        string role, string path, string title, string? labels, string current)
    {
        string html = await RenderAsync(role, path);
        var view = NavigationModel.Section(path, role, supportTools: false);
        Assert.NotNull(view);
        Assert.Equal(title, view.Title);

        Assert.Single(Regex.Matches(html, "<nav "));
        Assert.Contains($"<nav class=\"ui1-tabs\" aria-label=\"{Encode(title)}\">", html);
        Assert.Contains($">{Encode(title)}</span>", html);

        // Real links, in the model's order, to the model's routes.
        var links = Regex.Matches(html, @"<a class=""ui1-tabs-link ([^""]*)"" href=""([^""]+)""( aria-current=""page"")?>([^<]+)</a>")
            .Select(match => (Current: match.Groups[3].Success, Marked: match.Groups[1].Value.Contains("is-current"),
                Href: match.Groups[2].Value, Label: System.Net.WebUtility.HtmlDecode(match.Groups[4].Value)))
            .ToList();
        Assert.Equal(view.Tabs.Select(tab => (tab.Href, tab.Label)), links.Select(link => (link.Href, link.Label)));
        if (labels != null)
            Assert.Equal(labels.Split('|'), links.Select(link => link.Label));

        // Exactly one tab is the open page, said to screen readers and drawn the same way.
        var open = Assert.Single(links, link => link.Current);
        Assert.Equal(current, open.Label);
        Assert.All(links, link => Assert.Equal(link.Current, link.Marked));
    }

    [Theory]
    [InlineData(AccessControl.Admin, "login")]              // outside the model
    [InlineData(AccessControl.Admin, "change-password")]
    [InlineData(AccessControl.Admin, "no-such-page")]
    [InlineData(AccessControl.Operator, "visitors")]        // a section with one page
    [InlineData(AccessControl.Viewer, "")]
    public async Task NothingToChoose_DrawsNothing(string role, string path)
    {
        Assert.Null(NavigationModel.Section(path, role, supportTools: false));

        string html = await RenderAsync(role, path);
        Assert.DoesNotContain("<nav", html);
        Assert.DoesNotContain("ui1-tabs", html);
    }

    [Fact]
    public async Task SupportTools_AppearOnlyWithTheSetting_AndOnlyForAnAdmin()
    {
        string off = await RenderAsync(AccessControl.Admin, "system-health");
        string on = await RenderAsync(AccessControl.Admin, "system-health", supportTools: true);
        string operatorOn = await RenderAsync(AccessControl.Operator, "system-health", supportTools: true);

        Assert.DoesNotContain("href=\"/anpr-dataset\"", off);
        Assert.Contains("href=\"/anpr-dataset\"", on);
        Assert.Contains("href=\"/anpr-readiness\"", on);
        Assert.DoesNotContain("anpr-", operatorOn);
    }

    [Fact]
    public async Task ASignedOutVisitor_SeesNoTabs()
    {
        string html = await RenderAsync(role: null, "alerts");
        Assert.DoesNotContain("ui1-tabs", html);
    }

    [Fact]
    public void TheLayoutDrawsTheStripOnce_AbovePageBody_AndNoPageAddsItsOwn()
    {
        string root = RepoRoot();
        string layout = File.ReadAllText(Path.Combine(root, "CampusGuard.Web", "Components", "Layout", "MainLayout.razor"));

        Assert.Single(Regex.Matches(layout, "<SectionTabs"));
        int header = layout.IndexOf("</header>", StringComparison.Ordinal);
        int tabs = layout.IndexOf("<SectionTabs />", StringComparison.Ordinal);
        int body = layout.IndexOf("@Body", StringComparison.Ordinal);
        Assert.True(header > 0 && tabs > header && body > tabs);

        foreach (string page in Directory.EnumerateFiles(Path.Combine(root, "CampusGuard.Web", "Components", "Pages"), "*.razor", SearchOption.AllDirectories))
            Assert.DoesNotContain("SectionTabs", File.ReadAllText(page));

        // The component asks the model and decides nothing itself.
        string component = File.ReadAllText(Path.Combine(root, "CampusGuard.Web", "Components", "Layout", "SectionTabs.razor"));
        Assert.Contains("NavigationModel.Section(CurrentPath, NavigationModel.RoleOf(auth.User), _supportTools)", component);
        Assert.DoesNotContain("IsInRole", component);
    }

    private static string Encode(string text) => System.Net.WebUtility.HtmlEncode(text);

    private static async Task<string> RenderAsync(string? role, string path, bool supportTools = false)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthorizationCore();
        services.AddCascadingAuthenticationState();
        services.AddSingleton<AuthenticationStateProvider>(new FixedState(role));
        services.AddSingleton<NavigationManager>(new FixedNavigation("http://localhost/" + path));
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [NavigationModel.SupportToolsKey] = supportTools ? "true" : "false" })
            .Build());

        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        return await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<SectionTabs>()).ToHtmlString());
    }

    private static string RepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "CampusGuard.slnx")))
            directory = directory.Parent;

        return directory?.FullName ?? throw new InvalidOperationException("CampusGuard.slnx was not found above the test folder.");
    }

    private sealed class FixedState(string? role) : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync()
        {
            var identity = role == null
                ? new ClaimsIdentity()
                : new ClaimsIdentity([new Claim(ClaimTypes.Name, "tester"), new Claim(ClaimTypes.Role, role)], "test");
            return Task.FromResult(new AuthenticationState(new ClaimsPrincipal(identity)));
        }
    }

    private sealed class FixedNavigation : NavigationManager
    {
        public FixedNavigation(string uri) => Initialize("http://localhost/", uri);
    }
}
