using System.Net;
using System.Security.Claims;
using System.Text.RegularExpressions;
using CampusGuard.Core.Application.Common;
using CampusGuard.Web.Components.Layout;
using CampusGuard.Web.Configuration;
using CampusGuard.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace CampusGuard.Tests;

/// <summary>
/// TRIAL-1b: a client never sees another client's name. The sidebar line under
/// "CampusGuard" comes from <c>Dashboard:SiteName</c>; missing or blank shows what
/// the KUST pilot has always shown, so the pilot is unchanged. No page, script or
/// style of the dashboard names KUST itself.
/// </summary>
public class Trial1bSiteNameTests
{
    // ---- The rule -------------------------------------------------------------

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t \r\n")]
    public void AMissingOrBlankSetting_MeansThePilotsLine(string? configured)
    {
        Assert.Equal("KUST Security Operations", DashboardSettings.DefaultSiteName);
        Assert.Equal(DashboardSettings.DefaultSiteName, DashboardSettings.ResolveSiteName(configured));
    }

    [Theory]
    [InlineData("Test Mall", "Test Mall")]
    [InlineData("  Test Mall  ", "Test Mall")]
    [InlineData("Security trial", "Security trial")]
    public void TheSetting_IsShownTrimmed(string configured, string shown) =>
        Assert.Equal(shown, DashboardSettings.ResolveSiteName(configured));

    [Fact]
    public void ALongerValue_IsCutAt40Characters()
    {
        string forty = new('m', 40);
        Assert.Equal(40, DashboardSettings.SiteNameMaxLength);
        Assert.Equal(forty, DashboardSettings.ResolveSiteName(forty));
        Assert.Equal(forty, DashboardSettings.ResolveSiteName(forty + "XYZ"));

        // No space is left at the cut, and a character pair is never split.
        Assert.Equal(new string('m', 38), DashboardSettings.ResolveSiteName(new string('m', 38) + "  tail"));
        Assert.Equal(new string('m', 39), DashboardSettings.ResolveSiteName(new string('m', 39) + "\U0001F600tail"));
    }

    [Fact]
    public void ThePilotsConfigs_DoNotSetIt_SoThePilotKeepsItsLine()
    {
        string root = Ops2ServiceHostingTests.RepoRoot();
        foreach (string file in new[]
        {
            Path.Combine(root, "CampusGuard.Web", "appsettings.json"),
            Path.Combine(root, "deploy", "config", "production", "web.json")
        })
        {
            var configuration = new ConfigurationBuilder().AddJsonFile(file).Build();
            Assert.Null(configuration[DashboardSettings.SiteNameKey]);
            Assert.Equal(DashboardSettings.DefaultSiteName, DashboardSettings.ResolveSiteName(configuration));
        }
    }

    // ---- The sidebar, rendered for real -----------------------------------------------

    [Fact]
    public async Task TheSidebar_ShowsThePilotsLine_WhenTheSettingIsMissing()
    {
        string html = await RenderNavMenuAsync(siteName: null);
        Assert.Equal("KUST Security Operations", SiteLine(html));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task TheSidebar_ShowsThePilotsLine_WhenTheSettingIsBlank(string siteName)
    {
        string html = await RenderNavMenuAsync(siteName);
        Assert.Equal("KUST Security Operations", SiteLine(html));
    }

    [Theory]
    [InlineData(AccessControl.Admin)]
    [InlineData(AccessControl.Viewer)]
    [InlineData(null)]                      // signed out
    public async Task TheSidebar_ShowsTheConfiguredName_AndNoKust(string? role)
    {
        string html = await RenderNavMenuAsync(" Test Mall ", role);
        Assert.Equal("Test Mall", SiteLine(html));
        Assert.Contains("CampusGuard", html);
        Assert.DoesNotContain("KUST", html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task TheConfiguredName_IsDrawnAsText()
    {
        string html = await RenderNavMenuAsync("Dolmen's <b>Mall</b> & Co");
        Assert.Equal("Dolmen's <b>Mall</b> & Co", SiteLine(html));
        Assert.DoesNotContain("<b>", html);
    }

    // ---- Nothing else names KUST ------------------------------------------------------

    [Fact]
    public void NoPageScriptOrStyleOfTheDashboard_NamesKust()
    {
        string web = Path.Combine(Ops2ServiceHostingTests.RepoRoot(), "CampusGuard.Web");
        var offenders = new List<string>();
        int checkedFiles = 0;
        foreach (string pattern in new[] { "*.razor", "*.js", "*.css", "*.html" })
        {
            foreach (string file in Directory.EnumerateFiles(web, pattern, SearchOption.AllDirectories))
            {
                string relative = Path.GetRelativePath(web, file);
                string first = relative.Split(Path.DirectorySeparatorChar)[0];
                if (first is "bin" or "obj") continue;
                checkedFiles++;
                if (Regex.IsMatch(File.ReadAllText(file), "KUST|Kohat", RegexOptions.IgnoreCase))
                    offenders.Add(relative);
            }
        }

        Assert.True(checkedFiles > 50, $"Only {checkedFiles} files were checked.");
        Assert.True(offenders.Count == 0,
            "A client must not see another client's name; use Dashboard:SiteName or neutral text: " + string.Join(", ", offenders));

        string persons = File.ReadAllText(Path.Combine(web, "Components", "Pages", "Persons.razor"));
        Assert.Contains("placeholder=\"e.g. STAFF-0042\"", persons);
    }

    // ---- Helpers ------------------------------------------------------------------------

    private static string SiteLine(string html)
    {
        // Scoped CSS adds a b-xxxx attribute, so the tag is matched loosely.
        var match = Assert.Single(Regex.Matches(html, "<span class=\"ui1-side-site\"[^>]*>([^<]*)</span>"));
        return WebUtility.HtmlDecode(match.Groups[1].Value);
    }

    private static async Task<string> RenderNavMenuAsync(string? siteName, string? role = AccessControl.Admin)
    {
        var values = new Dictionary<string, string?>();
        if (siteName != null) values[DashboardSettings.SiteNameKey] = siteName;

        var state = new FixedState(role);
        var mediator = new UnusedMediator();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthorizationCore();
        services.AddCascadingAuthenticationState();
        services.AddSingleton<AuthenticationStateProvider>(state);
        services.AddSingleton<NavigationManager>(new FixedNavigation("http://localhost/live"));
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(values).Build());
        services.AddSingleton(new OpenAlertCounter(mediator,
            new CurrentUserScopeService(state, mediator, new UnusedActor()), NullLogger<OpenAlertCounter>.Instance));

        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        return await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<NavMenu>()).ToHtmlString());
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

    /// <summary>The sidebar only reads the counter; nothing may ask the database.</summary>
    private sealed class UnusedMediator : IMediator
    {
        public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The sidebar must not query anything to draw the site line.");
    }

    private sealed class UnusedActor : ICurrentActor
    {
        public Task<CurrentActor> GetAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The sidebar must not read the account to draw the site line.");
    }
}
