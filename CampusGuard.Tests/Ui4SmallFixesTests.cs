using System.Security.Claims;
using System.Text.RegularExpressions;
using CampusGuard.Core.Application.Activity;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Web.Components.Pages;
using CampusGuard.Web.Navigation;

namespace CampusGuard.Tests;

/// <summary>
/// UI-4 step 4: two of the three small fixes. The notification panel's words,
/// colours and device names; and the "no access" view for a signed-in account
/// whose role does not include a page (sign-in stays for someone who is not
/// signed in). The third fix (whole-frame files with no record) is tested with
/// the Unknown faces page (Ui3Unknowns*Tests).
/// </summary>
public class Ui4SmallFixesTests
{
    private const string GateB = Ui4PageHost.GateB;         // "Gate B [Group: Hostels | Side: North]"

    // ====================================================================
    // 1. The notification panel ("Recent activity" in the top bar)
    // ====================================================================

    private static AccessLog Face(bool matched, string category = "Normal", string decision = "Grant",
        string classification = EventClassification.Observation) => new()
    {
        Id = 1, TimestampUtc = DateTime.UtcNow, PersonId = matched ? 7 : null, CameraId = GateB, Similarity = matched ? 0.8 : 0.2,
        IsMatch = matched, Direction = "Entry", Decision = matched ? decision : "Review",
        Category = matched ? category : "Unknown", EventClassification = classification,
        VerificationLevel = VerificationLevel.Unverified
    };

    private static PlateEvent Plate(string category = "Normal") => new()
    {
        Id = 2, TimestampUtc = DateTime.UtcNow, PlateText = "LEB 1234", CameraId = GateB, Category = category, Decision = "Observed"
    };

    [Fact]
    public void AnUnmatchedFace_IsUnknownPerson_InTheNeutralColour()
    {
        var line = ShellActivity.From(Face(matched: false));

        // WATCH-1: an unknown face is normal at a mall: neutral grey, never red, no longer amber.
        Assert.Equal("Unknown person", line.Title);
        Assert.Equal(ShellActivity.Plain, line.Type);
        Assert.NotEqual(ShellActivity.Threat, line.Type);
        Assert.NotEqual("Security Alert", line.Title);
        Assert.Equal("Seen at Gate B", line.Details);
    }

    [Fact]
    public void RedIsOnlyForAThreat()
    {
        // Design guide, rule 2: a colour keeps one meaning.
        Assert.Equal(("Watchlist", "is-threat"), Words(ShellActivity.From(Face(matched: true, category: "Blacklist"))));
        Assert.Equal(("Watchlist plate", "is-threat"), Words(ShellActivity.From(Plate("Blacklist"))));
        Assert.Equal(("Denied", "is-threat"),
            Words(ShellActivity.From(Face(matched: true, decision: "Reject", classification: EventClassification.Access))));

        Assert.Equal(("Unknown person", ""), Words(ShellActivity.From(Face(matched: false))));        // WATCH-1: grey
        Assert.Equal(("Recognised", "is-ok"), Words(ShellActivity.From(Face(matched: true))));       // WATCH-1: green
        Assert.Equal(("Plate read", ""), Words(ShellActivity.From(Plate())));
        Assert.Equal(("Plate read", ""), Words(ShellActivity.From(Plate("VIP"))));
        Assert.Equal(("Entry granted", "is-ok"),
            Words(ShellActivity.From(Face(matched: true, classification: EventClassification.Access))));

        // Every outcome's colour is the All activity page's colour for it.
        foreach (var outcome in Enum.GetValues<ActivityOutcome>())
        {
            bool threat = outcome is ActivityOutcome.Watchlist or ActivityOutcome.WatchlistPlate or ActivityOutcome.Denied;
            Assert.Equal(threat, ShellActivity.TypeOf(outcome) == ShellActivity.Threat);
        }

        static (string, string) Words(ShellActivityLine line) => (line.Title, line.Type);
    }

    [Fact]
    public void ADevice_IsShownByItsDisplayName_NeverWithTheStoredBracketPart()
    {
        var face = ShellActivity.From(Face(matched: true));
        var entry = ShellActivity.From(Face(matched: true, classification: EventClassification.Access));
        var plate = ShellActivity.From(Plate());

        Assert.Equal("Seen at Gate B", face.Details);
        Assert.Equal("At Gate B", entry.Details);
        Assert.Equal("LEB 1234 at Gate B", plate.Details);
        foreach (var line in new[] { face, entry, plate })
        {
            Assert.DoesNotContain("[Group:", line.Title + line.Details);
            Assert.DoesNotContain("Hostels", line.Details);
        }
    }

    [Fact]
    public void TheLayout_TakesThePanelsWordsFromShellActivity_AndKeepsTheScopeFilter()
    {
        string layout = Ui4PageHost.Source("CampusGuard.Web", "Components", "Layout", "MainLayout.razor");
        string load = layout[layout.IndexOf("private void LoadAlerts()", StringComparison.Ordinal)..];
        load = load[..load.IndexOf("private static string AccountName", StringComparison.Ordinal)];

        Assert.Contains("alerts.Add(ShellActivity.From(log));", load);
        Assert.Contains("alerts.Add(ShellActivity.From(plate));", load);

        // No words, colours or stored camera names of its own any more.
        foreach (string old in new[] { "Security Alert", "Access Authorized", "Unknown face detected", "Vehicle Detection", ".CameraId", "\"critical\"" })
            Assert.DoesNotContain(old, load);

        // What an account may see is unchanged: every row passes its scope first.
        Assert.Contains("ScopeRules.AllowsAccessLog(scope, l)", load);
        Assert.Contains("ScopeRules.AllowsPlateEvent(scope, p)", load);
        Assert.Contains("_scope ?? CampusGuard.Core.Application.Users.UserScope.Empty", load);
    }

    // ====================================================================
    // 2. No access is not sign-in
    // ====================================================================

    private static ClaimsPrincipal SignedIn(string role) =>
        new(new ClaimsIdentity([new Claim(ClaimTypes.Role, role)], "test"));

    private static readonly ClaimsPrincipal Nobody = new(new ClaimsIdentity());

    [Theory]
    [InlineData("/cameras", AccessControl.Operator)]
    [InlineData("/users", AccessControl.Operator)]
    [InlineData("http://localhost/audit?x=1", AccessControl.Operator)]
    [InlineData("/alerts", AccessControl.Viewer)]
    [InlineData("/cameras", AccessControl.Viewer)]
    [InlineData("/anpr-readiness", AccessControl.Admin)]            // refused by something other than the role
    public void ASignedInAccount_ThatAPageRefuses_GetsTheNoAccessView(string path, string role)
    {
        Assert.Equal(RefusedAnswer.NoAccess, NavigationModel.AnswerWhenRefused(path, SignedIn(role)));
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/cameras")]
    [InlineData("/live")]
    [InlineData("/no-access")]
    [InlineData(null)]
    public void SomeoneWhoIsNotSignedIn_StillGoesToSignIn(string? path)
    {
        Assert.Equal(RefusedAnswer.SignIn, NavigationModel.AnswerWhenRefused(path, Nobody));
        Assert.Equal(RefusedAnswer.SignIn, NavigationModel.AnswerWhenRefused(path, null));
    }

    [Theory]
    [InlineData(AccessControl.Operator)]
    [InlineData(AccessControl.Viewer)]
    public void OnOverview_AnOperatorOrAViewer_IsTakenToLive_NotToldNo(string role)
    {
        Assert.Equal(RefusedAnswer.Live, NavigationModel.AnswerWhenRefused("/", SignedIn(role)));
        Assert.Equal(RefusedAnswer.Live, NavigationModel.AnswerWhenRefused("http://localhost/", SignedIn(role)));
    }

    [Fact]
    public void TheRule_IsWiredInTheRouter_AndInTheCookie()
    {
        string routes = Ui4PageHost.Source("CampusGuard.Web", "Components", "Routes.razor");
        string refused = routes[routes.IndexOf("<NotAuthorized", StringComparison.Ordinal)..routes.IndexOf("</NotAuthorized>", StringComparison.Ordinal)];

        // Inside the app: one switch on the rule, each answer once.
        Assert.Contains("@switch (NavigationModel.AnswerWhenRefused(Navigation.Uri, auth.User))", refused);
        Assert.Matches(@"case RefusedAnswer\.NoAccess:\s*<NoAccess />", refused);
        Assert.Matches(@"case RefusedAnswer\.Live:\s*<RedirectToPage ", refused);
        Assert.Matches(@"default:\s*<RedirectToLogin />", refused);
        Assert.Single(Regex.Matches(refused, "<RedirectToLogin />"));

        // A full page request: the cookie sends a signed-in account to the view, anyone else to sign-in.
        string program = Ui4PageHost.Source("CampusGuard.Web", "Program.cs");
        Assert.Contains("options.LoginPath = \"/login\";", program);
        Assert.Contains("options.AccessDeniedPath = CampusGuard.Web.Navigation.NavigationModel.NoAccessRoute;", program);
        Assert.DoesNotContain("options.AccessDeniedPath = \"/login\";", program);
        Assert.Equal("/no-access", NavigationModel.NoAccessRoute);
    }

    [Fact]
    public void TheView_IsAPageForSignedInAccountsOnly_ThatReadsNothing()
    {
        string page = Ui4PageHost.Source("CampusGuard.Web", "Components", "Pages", "NoAccess.razor");

        Assert.Contains("@page \"/no-access\"", page);
        Assert.Contains("@attribute [Microsoft.AspNetCore.Authorization.Authorize]", page);     // not signed in: sign-in
        Assert.DoesNotContain("Roles =", page);                                                 // every role may be told
        Assert.DoesNotContain("@inject", page);
        Assert.DoesNotContain("@code", page);
        Assert.Contains("<PageHeader Title=\"@NoAccessView.Title\" Purpose=\"@NoAccessView.Line\" />", page);
        Assert.Contains("href=\"@NavigationModel.LiveRoute\"", page);

        Assert.Equal("You do not have access to this page", NoAccessView.Title);
        Assert.Equal("Go to Live", NoAccessView.GoToLive);
        Assert.DoesNotContain("\n", NoAccessView.Line);                                         // one line

        // It is not in anybody's menu or palette, and Live is a page every role may open.
        foreach (string role in new[] { AccessControl.Admin, AccessControl.Operator, AccessControl.Viewer })
        {
            Assert.DoesNotContain(NavigationModel.Commands(role, supportTools: true), command => command.Href == NavigationModel.NoAccessRoute);
            Assert.True(NavigationModel.CanOpen(NavigationModel.LiveRoute, role));
        }

        string sheet = Regex.Replace(
            Ui4PageHost.Source("CampusGuard.Web", "Components", "Pages", "NoAccess.razor.css"), @"/\*.*?\*/", "", RegexOptions.Singleline);
        Assert.DoesNotMatch(@"#[0-9a-fA-F]{3,8}\b", sheet);
        Assert.Matches(@"\.na-page \.na-go \{[^}]*min-height: var\(--ui-control\);", sheet);   // UI-T: the button height token
        Assert.Contains("outline: 3px solid var(--ui-focus);", sheet);
        foreach (Match size in Regex.Matches(sheet, @"font-size:\s*(\d+)px"))
            Assert.True(int.Parse(size.Groups[1].Value) >= 12);
    }

    [Theory]
    [InlineData(AccessControl.Operator)]
    [InlineData(AccessControl.Viewer)]
    [InlineData(AccessControl.Admin)]
    public async Task TheView_SaysSoInOneLine_AndOffersLive(string role)
    {
        using var t = new Ui4PageHost(role, address: "http://localhost/cameras");

        string html = await t.RenderAsync<NoAccess>();

        Assert.Matches(@"<h1[^>]*>You do not have access to this page</h1>", html);
        Assert.Contains("Your account&#x27;s role does not include it. Ask an administrator if you need it.", html);
        Assert.Matches(@"<a class=""na-go"" href=""/live""[^>]*>Go to Live</a>", html);

        // One action, no sign-in form, and nothing about the page that was asked for.
        Assert.Single(Regex.Matches(html, "<a "));
        Assert.DoesNotContain("Sign in", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("password", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("cameras", html, StringComparison.OrdinalIgnoreCase);
        Assert.Null(t.NavigatedTo);
        Assert.Empty(t.Mediator.Sent);                                      // it reads nothing
    }
}
