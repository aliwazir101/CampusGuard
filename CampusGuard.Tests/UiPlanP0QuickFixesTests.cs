using System.Net;
using System.Text.RegularExpressions;
using CampusGuard.Web.Components.Common;
using CampusGuard.Web.Components.Pages;
using CampusGuard.Web.Components.UI;
using CampusGuard.Web.Configuration;
using CampusGuard.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CampusGuard.Tests;

/// <summary>
/// UI-PLAN P0, the rest after P0a: the table's broken characters, the sign-in
/// words (owner decision D17) and browser titles, the small pages (Not found,
/// Error; Coming soon removed, D11), the reconnect box, the toasts, and the
/// title's focus box.
/// </summary>
public sealed class UiPlanP0QuickFixesTests
{
    private static string Web(params string[] parts) => Ui4PageHost.Source(["CampusGuard.Web", .. parts]);

    private static string NoComments(string css) => Regex.Replace(css, @"/\*.*?\*/", "", RegexOptions.Singleline);

    // ---- the broken characters -------------------------------------------

    [Fact]
    public void EnterpriseGrid_ShowsRealArrowsDashAndQuotes()
    {
        string grid = Web("Components", "Common", "EnterpriseGrid.razor");

        // Sort arrows, the "1–25 of 80" dash, the quotes round a search, the pager's arrows.
        foreach (string text in new[] { "↓", "↑", "↕", "–", "‘", "’", "«", "‹", "›", "»" })
            Assert.Contains(text, grid);
    }

    [Fact]
    public void NoWebMarkupOrCode_HoldsCharactersSavedInTheWrongEncoding()
    {
        // UTF-8 read as Windows-1252 and saved again: "â†“" in place of "↓", "Â«" in place of "«".
        var misread = new Regex("[ÂÃâ][\u0080-˿‐-™]");
        string web = Path.Combine(Ui4PageHost.Root(), "CampusGuard.Web");
        var broken = Directory.EnumerateFiles(web, "*.*", SearchOption.AllDirectories)
            .Where(file => file.EndsWith(".razor", StringComparison.Ordinal) || file.EndsWith(".cs", StringComparison.Ordinal))
            .Where(file => !file.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                        && !file.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            .Where(file => misread.IsMatch(File.ReadAllText(file)))
            .Select(Path.GetFileName)
            .ToList();

        Assert.Empty(broken);
    }

    // ---- sign-in (D17) -------------------------------------------------------

    [Fact]
    public void SignIn_RefusesWithOnePlainMessage()
    {
        Assert.Equal("The username or password is not right.", AccountSignIn.InvalidCredentials);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData("  City Mall  ", "City Mall")]
    public void SignIn_ShowsTheSiteNameOnlyWhenOneIsSet(string? configured, string? expected)
    {
        var settings = new Dictionary<string, string?>();
        if (configured != null)
            settings[DashboardSettings.SiteNameKey] = configured;
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();

        Assert.Equal(expected, DashboardSettings.SignInSiteLine(configuration));
        Assert.Null(DashboardSettings.SignInSiteLine(null));
    }

    [Fact]
    public void SignIn_AndChangePassword_HaveTheirOwnNamesAsBrowserTitles()
    {
        Assert.Contains("<PageTitle>Sign in - CampusGuard</PageTitle>", Web("Components", "Pages", "Login.razor"));
        Assert.Contains("<PageTitle>Change password - CampusGuard</PageTitle>", Web("Components", "Pages", "ChangePassword.razor"));
        Assert.DoesNotContain("Secure Gateway", Web("Components", "Pages", "Login.razor"));
        Assert.DoesNotContain("Reset Credentials", Web("Components", "Pages", "ChangePassword.razor"));
    }

    // ---- small pages ---------------------------------------------------------

    [Fact]
    public async Task NotFound_SaysSoInPlainWords_AndLeadsToLive()
    {
        string html = await RenderAsync<NotFound>();

        Assert.Matches(@"<h1 class=""uic-lead-h""[^>]*>Page not found</h1>", html);
        Assert.Contains(SmallPagesView.NotFoundLine, html);
        Assert.Contains("href=\"/live\"", html);
        Assert.Contains(">Go to Live</a>", html);

        string page = Web("Components", "Pages", "NotFound.razor");
        Assert.Contains("@page \"/not-found\"", page);
        Assert.Contains("@layout MainLayout", page);
        Assert.Contains("<PageTitle>Page not found - CampusGuard</PageTitle>", page);
    }

    [Fact]
    public async Task Error_HasNoDevelopmentText_AndKeepsTheRequestNumberInSmallPrint()
    {
        var context = new DefaultHttpContext { TraceIdentifier = "0HTEST:00000001" };
        string html = await RenderAsync<CascadingValue<HttpContext>>(new Dictionary<string, object?>
        {
            [nameof(CascadingValue<HttpContext>.Value)] = context,
            [nameof(CascadingValue<HttpContext>.ChildContent)] = (RenderFragment)(builder =>
            {
                builder.OpenComponent<CampusGuard.Web.Components.Pages.Error>(0);
                builder.CloseComponent();
            })
        });

        Assert.Matches(@"<h1 class=""uic-lead-h""[^>]*>Something went wrong</h1>", html);
        Assert.Contains(SmallPagesView.ErrorLine, html);
        Assert.Contains(">Go to Live</a>", html);
        Assert.Matches(@"<div class=""er-ref""[^>]*>Request number for the administrator: <span class=""er-ref-id""[^>]*>\S+</span>", html);
        foreach (string text in new[] { "Development", "ASPNETCORE_ENVIRONMENT", "Swapping", "text-danger" })
            Assert.DoesNotContain(text, html);

        string page = Web("Components", "Pages", "Error.razor");
        Assert.Contains("@page \"/Error\"", page);
        Assert.Contains("<PageTitle>Something went wrong - CampusGuard</PageTitle>", page);
        Assert.Contains("RequestId = System.Diagnostics.Activity.Current?.Id ?? HttpContext?.TraceIdentifier;", page);
    }

    [Fact]
    public void ComingSoon_IsGone()
    {
        Assert.False(File.Exists(Path.Combine(Ui4PageHost.Root(), "CampusGuard.Web", "Components", "Pages", "ComingSoon.razor")));
        Assert.DoesNotContain(typeof(NotFound).Assembly.GetTypes(), type => type.Name == "ComingSoon");
    }

    // ---- the reconnect box ---------------------------------------------------

    [Fact]
    public void ReconnectBox_SpeaksPlainly_AndKeepsRetryAndResume()
    {
        string box = Web("Components", "Layout", "ReconnectModal.razor");
        string script = Web("Components", "Layout", "ReconnectModal.razor.js");

        // Blazor's own ids and state classes stay.
        Assert.Contains("<dialog id=\"components-reconnect-modal\"", box);
        Assert.Contains("id=\"components-seconds-to-next-attempt\"", box);
        Assert.Contains("id=\"components-reconnect-button\" class=\"rc-btn components-reconnect-failed-visible\"", box);
        Assert.Contains("id=\"components-resume-button\" class=\"rc-btn components-pause-visible components-resume-failed-visible\"", box);
        Assert.Contains("retryButton.addEventListener(\"click\", retry);", script);
        Assert.Contains("resumeButton.addEventListener(\"click\", resume);", script);

        // The words, and a Reload button where trying again has failed.
        Assert.Contains("Connection lost. Trying again&hellip;", box);
        Assert.Contains("Could not reconnect. Reload the page.", box);
        Assert.Contains("id=\"components-reload-button\" class=\"rc-btn is-key components-reconnect-failed-visible components-resume-failed-visible\"", box);
        Assert.Contains("reloadButton.addEventListener(\"click\", () => location.reload());", script);
        Assert.Contains("aria-live=\"polite\"", box);
        Assert.DoesNotContain("Rejoin", box);
        Assert.DoesNotMatch(@"<p[\s>]", box);                      // the older sheets mute every p

        // The older sheets switch every animation off with !important, so the box must be
        // visible without one (it once waited at opacity 0 for a fade-in that never ran).
        string sheet = NoComments(Web("Components", "Layout", "ReconnectModal.razor.css"));
        Assert.DoesNotContain("opacity", sheet);
        Assert.DoesNotContain("animation", sheet);
        Assert.DoesNotContain("components-rejoining-animation", box);
        Assert.Contains("<svg class=\"rc-mark\"", box);

        // Blazor keeps "show" while it retries: only the line with the seconds is shown then.
        Assert.Matches(@"#components-reconnect-modal\.components-reconnect-retrying \.components-reconnect-first-attempt-visible\s*\{\s*display: none;\s*\}", sheet);
    }

    // ---- the toasts ----------------------------------------------------------

    [Theory]
    [InlineData(ToastSeverity.Success, Tone.Success, false)]
    [InlineData(ToastSeverity.Info, Tone.Info, false)]
    [InlineData(ToastSeverity.Warning, Tone.Warning, false)]
    [InlineData(ToastSeverity.Error, Tone.Danger, true)]
    public void EveryToastKind_HasTheToneOfItsMeaning(ToastSeverity severity, Tone tone, bool urgent)
    {
        Assert.Equal(tone, ToastView.ToneOf(severity));
        Assert.Equal(urgent, ToastView.IsUrgent(severity));
    }

    [Fact]
    public async Task Toasts_AreAnnounced_AndCloseWithANamedButton()
    {
        string html = await RenderToastsAsync(toasts =>
        {
            toasts.Success("Camera saved", "Front gate is on.");
            toasts.Error("Could not save", "Try again.");
        });

        Assert.Matches(@"<div class=""tst-stack"" role=""status"" aria-live=""polite""[^>]*>", html);
        Assert.Equal(2, Ui4PageHost.Count(html, "class=\"tst-item "));
        Assert.Equal(1, Ui4PageHost.Count(html, "role=\"alert\""));
        Assert.Contains(Tone.Success.Style(), html);
        Assert.Contains(Tone.Danger.Style(), html);
        Assert.Matches(@"<div class=""tst-head""[^>]*>Camera saved</div>", html);
        Assert.Matches(@"<div class=""tst-line""[^>]*>Try again\.</div>", html);
        Assert.Equal(2, Regex.Matches(html, @"<button type=""button"" class=""tst-close"" aria-label=""Close""[^>]*>").Count);

        // No characters as icons and no dark colours of its own.
        foreach (string text in new[] { "✔", "✖", "⚠", "ℹ", "×", "#" })
            Assert.DoesNotContain(text, html);
    }

    // ---- the sheets of the shared boxes ---------------------------------------

    [Theory]
    [InlineData("Common", "ToastContainer.razor.css")]
    [InlineData("Layout", "ReconnectModal.razor.css")]
    public void SharedBoxSheets_UseTheShellTokens(string folder, string file)
    {
        string sheet = NoComments(Web("Components", folder, file));
        string shell = Web("wwwroot", "css", "campusguard-ui1-shell.css");

        Assert.DoesNotMatch(@"#[0-9a-fA-F]{3,8}\b", Regex.Replace(sheet, @"#components-[a-z-]+", ""));
        Assert.DoesNotMatch(@"\b(rgb|rgba|hsl|hsla)\(", sheet);
        Assert.DoesNotContain("!important", sheet);
        Assert.DoesNotContain("white", sheet);
        Assert.Contains("outline: 3px solid var(--ui-focus);", sheet);
        foreach (Match token in Regex.Matches(sheet, @"var\((--ui-[a-z0-9-]+)"))
            Assert.True(shell.Contains(token.Groups[1].Value + ":", StringComparison.Ordinal), $"{file}: {token.Groups[1].Value} is not a shell token");
    }

    [Fact]
    public void ToastsMarkup_HasNoInlineColours()
    {
        string toasts = Web("Components", "Common", "ToastContainer.razor");

        Assert.DoesNotContain("style=\"position", toasts);
        Assert.DoesNotMatch(@"#[0-9a-fA-F]{3,8}\b", toasts);
        Assert.DoesNotContain("&times;", toasts);
        Assert.Contains("style=\"@ToastView.ToneOf(toast.Severity).Style()\"", toasts);
    }

    // ---- the title's focus box -----------------------------------------------

    [Fact]
    public void TheTitle_KeepsTheFocusAfterAMove_ButShowsNoBox()
    {
        // The router still focuses the page's h1 (screen readers start there) ...
        Assert.Contains("<FocusOnNavigate RouteData=\"routeData\" Selector=\"h1\" />", Web("Components", "Routes.razor"));

        // ... and the shell sheet hides only the box of that app-set focus: the title gets
        // tabindex="-1" from the router, so the keyboard never stops on it.
        string shell = NoComments(Web("wwwroot", "css", "campusguard-ui1-shell.css"));
        Assert.Matches(@"\.ui1-frame h1\[tabindex=""-1""\]:focus\s*\{\s*outline: none;\s*\}", shell);
    }

    // ---- helpers -------------------------------------------------------------

    private static Task<string> RenderAsync<TComponent>(Dictionary<string, object?>? parameters = null)
        where TComponent : IComponent => RenderAsync<TComponent>(new ServiceCollection(), parameters);

    private static async Task<string> RenderAsync<TComponent>(ServiceCollection services, Dictionary<string, object?>? parameters)
        where TComponent : IComponent
    {
        await using var provider = services.AddLogging().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        string html = await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<TComponent>(
            parameters is null ? ParameterView.Empty : ParameterView.FromDictionary(parameters))).ToHtmlString());
        return WebUtility.HtmlDecode(html);
    }

    private static async Task<string> RenderToastsAsync(Action<ToastService> raise)
    {
        var toasts = new ToastService();
        await using var provider = new ServiceCollection().AddLogging().AddSingleton(toasts).BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        var root = await renderer.Dispatcher.InvokeAsync(() => renderer.RenderComponentAsync<ToastContainer>());

        // The container adds each toast on the renderer's dispatcher.
        await renderer.Dispatcher.InvokeAsync(() => raise(toasts));
        string html = "";
        Assert.True(TestWaits.Until(() =>
        {
            html = renderer.Dispatcher.InvokeAsync(() => root.ToHtmlString()).GetAwaiter().GetResult();
            return Ui4PageHost.Count(html, "class=\"tst-item ") >= 2;
        }), "The toasts were not drawn.");
        return WebUtility.HtmlDecode(html);
    }
}
