using System.Text.RegularExpressions;
using CampusGuard.Core.Application.Activity;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Search;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Web.Components.Pages;
using CampusGuard.Web.Navigation;

namespace CampusGuard.Tests;

/// <summary>
/// UI-PLAN P4 (5.9 and the owner's note in 5.10): the shell's leftovers. A
/// signed-out page shows no camera or Worker state; the search says what it
/// searches, sends each result to a page the role may open and says when it
/// fails; the drawer is "Recent activity" and its rows open their record;
/// the clock names the server's zone; one version line; the certificate line
/// in plain words; the page error card in the Error page's words.
/// </summary>
public class UiP4ShellTests
{
    // ---- signed out -------------------------------------------------------

    [Fact]
    public void ASignedOutPage_ShowsNoStatusPillAndNoBell()
    {
        string layout = Layout();

        Assert.Matches(new Regex(@"<AuthorizeView>\s*<Authorized>\s*<a class=""ui1-bar-health @SystemStatusTone"""), layout);
        Assert.Matches(new Regex(@"<AuthorizeView>\s*<Authorized>\s*<button[^>]*class=""[^""]*ui1-bar-bell"), layout);
        Assert.Single(Regex.Matches(layout, @"class=""ui1-bar-health "));
    }

    // ---- search -----------------------------------------------------------

    [Fact]
    public void TheSearchHint_NamesWhatIsSearched_AndTheResultsUseItsWords()
    {
        Assert.Equal("Search people, plates, cameras or cards", ShellSearch.Placeholder);
        Assert.Equal("Plate", ShellSearch.KindLabel("Vehicle"));
        Assert.Equal("Card", ShellSearch.KindLabel("Credential"));
        Assert.Equal("Person", ShellSearch.KindLabel("Person"));
        Assert.Equal("Camera", ShellSearch.KindLabel("Camera"));

        string layout = Layout();
        Assert.Contains("aria-label=\"@ShellSearch.Placeholder\"", layout);
        Assert.Contains("@ShellSearch.KindLabel(hit.Kind)", layout);
        Assert.DoesNotContain("alerts or devices", layout);
    }

    [Theory]
    [InlineData(AccessControl.Admin, "Camera", "/cameras?q=Lobby", "/cameras?q=Lobby")]
    [InlineData(AccessControl.Operator, "Camera", "/cameras?q=Lobby", "/live")]
    [InlineData(AccessControl.Viewer, "Camera", "/cameras?q=Lobby", "/live")]
    [InlineData(AccessControl.Viewer, "Person", "/persons?q=S-001", "/persons?q=S-001")]
    [InlineData(AccessControl.Operator, "Vehicle", "/vehicles?plate=LEB%201234", "/vehicles?plate=LEB%201234")]
    [InlineData(AccessControl.Operator, "Credential", "/credentials?q=C-9", "/credentials?q=C-9")]
    public void EachResult_GoesToAPageTheRoleMayOpen(string role, string kind, string url, string expected)
    {
        var hit = new SearchHit(kind, "x", "y", url);

        Assert.Equal(expected, ShellSearch.Target(hit, role));
        Assert.True(NavigationModel.CanOpen(ShellSearch.Target(hit, role), role));
    }

    [Fact]
    public void APlateResult_CarriesThePlate_ForVehicles()
    {
        Assert.Equal("/vehicles?plate=LEB%201234", SearchLinks.VehicleUrl("LEB 1234"));
        Assert.Contains("SearchLinks.VehicleUrl(v.Plate)", Source("CampusGuard.Core", "Application", "Search", "GlobalSearch.cs"));
    }

    [Fact]
    public void AFailedSearch_SaysSo()
    {
        string layout = Layout();

        Assert.Equal("The search did not work. Try again in a moment.", ShellSearch.FailedLine);
        Assert.Matches(new Regex(@"@if \(_searchFailed\)\s*\{\s*<div class=""ui1-bar-find-none"" role=""alert"">@ShellSearch\.FailedLine</div>"), layout);
        Assert.Matches(new Regex(@"catch \(Exception ex\)\s*\{\s*Logger\.LogWarning\(ex, ""Top bar search failed\.""\);\s*_searchHits = new\(\);\s*_searchFailed = true;"), layout);
        Assert.Contains("NavigationManager.NavigateTo(ShellSearch.Target(hit, _role));", layout);
    }

    // ---- the drawer -------------------------------------------------------

    [Fact]
    public void TheDrawer_IsRecentActivity_AndEachRowOpensItsRecord()
    {
        string layout = Layout();
        int drawer = layout.IndexOf("<aside id=\"threat-log-panel\"", StringComparison.Ordinal);
        string body = layout[drawer..layout.IndexOf("</aside>", drawer, StringComparison.Ordinal)];

        Assert.Contains("<span class=\"alert-panel-title\">Recent activity</span>", body);
        Assert.DoesNotContain(">Alerts</span>", body);
        Assert.Contains("<a class=\"alert-card-cg @alert.Type\" href=\"@alert.Href\" @onclick=\"CloseThreatPanel\">", body);

        var log = new AccessLog
        {
            Id = 41, TimestampUtc = DateTime.UtcNow, CameraId = "Lobby", IsMatch = false, Decision = "Review",
            Category = "Unknown", EventClassification = EventClassification.Observation, VerificationLevel = VerificationLevel.Unverified
        };
        var plate = new PlateEvent { Id = 9, TimestampUtc = DateTime.UtcNow, PlateText = "LEB 1234", CameraId = "Lobby", Category = "Normal", Decision = "Observed" };

        Assert.Equal("/activity?record=F41", ShellActivity.From(log).Href);
        Assert.Equal("/activity?record=V9", ShellActivity.From(plate).Href);
    }

    [Fact]
    public void AllActivity_OpensTheLinkedRecord_WhenItsListHoldsIt()
    {
        var face = ActivityRecordMapper.From(new AccessLog
        {
            Id = 41, TimestampUtc = DateTime.UtcNow, CameraId = "Lobby", IsMatch = false, Decision = "Review",
            Category = "Unknown", EventClassification = EventClassification.Observation, VerificationLevel = VerificationLevel.Unverified
        }, person: null, authorityRevoked: false, cameras: []);
        var plate = ActivityRecordMapper.From(new PlateEvent { Id = 9, TimestampUtc = DateTime.UtcNow, PlateText = "LEB 1234", CameraId = "Lobby" }, cameras: []);

        Assert.Same(plate, ActivityView.FindRecord([face, plate], "V9"));
        Assert.Same(face, ActivityView.FindRecord([face, plate], "F41"));
        Assert.Null(ActivityView.FindRecord([face, plate], "F9"));
        Assert.Null(ActivityView.FindRecord([face, plate], null));

        string page = Source("CampusGuard.Web", "Components", "Pages", "Activity.razor");
        Assert.Contains("[SupplyParameterFromQuery(Name = \"record\")]", page);
        Assert.Contains("if (ActivityView.FindRecord(_state.Records(), RecordKey) is { } linked)", page);
    }

    // ---- clock, version, certificate, error card --------------------------

    [Fact]
    public void TheClock_NamesTheServersZone()
    {
        var now = new DateTime(2026, 12, 12, 8, 0, 0, DateTimeKind.Utc);

        Assert.Equal("PKT", ShellClock.Zone(TimeZoneInfo.FindSystemTimeZoneById("Pakistan Standard Time"), now));
        Assert.Equal("UTC", ShellClock.Zone(TimeZoneInfo.Utc, now));
        Assert.Equal("UTC+5:30", ShellClock.Zone(TimeZoneInfo.CreateCustomTimeZone("t1", TimeSpan.FromMinutes(330), "t1", "t1"), now));
        Assert.Equal("UTC-3", ShellClock.Zone(TimeZoneInfo.CreateCustomTimeZone("t2", TimeSpan.FromHours(-3), "t2", "t2"), now));

        string layout = Layout();
        Assert.Contains("<span class=\"ui1-bar-when-zone\" title=\"@_zoneName\">@_zone</span>", layout);
        Assert.DoesNotContain(">PKT<", layout);
    }

    [Fact]
    public void TheVersion_IsShownOnce_UnderTheMenu()
    {
        Assert.DoesNotContain("Version @AppVersion", Layout());
        Assert.Contains("NextGenZ", Source("CampusGuard.Web", "Components", "Layout", "NavMenu.razor"));
    }

    [Fact]
    public void ThePageErrorCard_UsesTheErrorPagesWords_AndKeepsRetry()
    {
        string layout = Layout();
        int start = layout.IndexOf("<div class=\"page-error-card\"", StringComparison.Ordinal);
        string card = layout[start..layout.IndexOf("</ErrorContent>", start, StringComparison.Ordinal)];

        Assert.Contains("SmallPagesView.ErrorTitle", card);
        Assert.Contains("SmallPagesView.PageErrorLine", card);
        Assert.Contains("@onclick=\"RecoverError\">Retry page</button>", card);
        Assert.DoesNotContain("&#9888;", card);
        Assert.Equal("Something went wrong", SmallPagesView.ErrorTitle);
    }

    private static string Layout() => Source("CampusGuard.Web", "Components", "Layout", "MainLayout.razor");

    private static string Source(params string[] parts) =>
        File.ReadAllText(Path.Combine([SolutionRoot(), .. parts]));

    private static string SolutionRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "CampusGuard.slnx")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("CampusGuard.slnx was not found above the test folder.");
    }
}
