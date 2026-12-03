using System.Reflection;
using CampusGuard.Core.Application.Users;
using CampusGuard.Web.Components.Pages;
using CampusGuard.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CampusGuard.Tests;

public sealed class OperatorDialogSemanticsTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    [Theory]
    [InlineData(false, "Access profile editor")]
    [InlineData(true, "Register visitor")]
    public async Task UI1_OperatorDialogHasAccessibleNameAndExplicitDismissAction(bool visitor, string label)
    {
        var page = Page(visitor);
        Set(page, visitor ? "_showRegisterWizard" : "_editorOpen", true);
        var html = await Render(page);
        Assert.Contains("role=\"dialog\"", html);
        Assert.Contains("aria-modal=\"true\"", html);
        Assert.Contains($"aria-label=\"{label}\"", html);
        Assert.Contains("data-dialog-close", html);
    }

    [Theory]
    [InlineData(false, "Search access profiles")]
    [InlineData(true, "Search visitors")]
    public async Task UI1_OperatorSearchHasNameIndependentOfPlaceholder(bool visitor, string label)
    {
        var html = await Render(Page(visitor));
        Assert.Contains($"aria-label=\"{label}\"", html);
    }

    [Fact]
    public async Task UI1_AccessProfileResetRemainsDisabledWithoutFilters()
    {
        var page = Page(false);
        var html = await Render(page);
        Assert.Matches("<button[^>]+disabled[^>]*>Reset</button>", html);
        Set(page, "_search", "isolated search");
        html = await Render(page);
        Assert.DoesNotMatch("<button[^>]+disabled[^>]*>Reset</button>", html);
    }

    private static ComponentBase Page(bool visitor)
    {
        ComponentBase page = visitor ? new Visitors() : new AccessProfiles();
        if (visitor) Set(page, "_ctx", new CurrentUserContext("isolated-ui", "Admin", UserScope.Unscoped));
        return page;
    }

    private static void Set(ComponentBase page, string field, object value) =>
        page.GetType().GetField(field, Private)!.SetValue(page, value);

    private static async Task<string> Render(ComponentBase page)
    {
        using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        return await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<MarkupProbe>(
            ParameterView.FromDictionary(new Dictionary<string, object?> { [nameof(MarkupProbe.Page)] = page }))).ToHtmlString());
    }

    // Production render tree; initialization is excluded to avoid timers, live
    // database access and SignalR. This verifies semantics, never CSS appearance.
    public sealed class MarkupProbe : ComponentBase
    {
        [Parameter] public ComponentBase Page { get; set; } = null!;
        protected override void BuildRenderTree(RenderTreeBuilder builder) =>
            Page.GetType().GetMethod("BuildRenderTree", Private)!.Invoke(Page, new object[] { builder });
    }
}
