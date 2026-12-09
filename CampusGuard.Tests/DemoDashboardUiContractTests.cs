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

    [Fact]
    public void Dashboard_PreservesAccessObservationAndAlertSeparation()
    {
        string source = ReadSource("CampusGuard.Web", "Components", "Pages", "Home.razor");

        Assert.True(source.Contains("Controlled Access", StringComparison.Ordinal));
        Assert.True(source.Contains("Camera Observation", StringComparison.Ordinal));
        Assert.True(source.Contains("Security Alert", StringComparison.Ordinal));
        Assert.True(source.Contains("GetAccessEventsQuery", StringComparison.Ordinal));
        Assert.True(source.Contains("GetCameraMatchesQuery", StringComparison.Ordinal));
        Assert.False(source.Contains("Camera Observation Entry", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Dashboard_UsesRuntimePilotMetricsInsteadOfHardCodedDemoCounts()
    {
        string source = ReadSource("CampusGuard.Web", "Components", "Pages", "Home.razor");

        Assert.True(source.Contains("Total Persons", StringComparison.Ordinal));
        Assert.True(source.Contains("Visitors On Campus", StringComparison.Ordinal));
        Assert.True(source.Contains("Vehicles Today", StringComparison.Ordinal));
        Assert.True(source.Contains("_persons.Count", StringComparison.Ordinal));
        Assert.True(source.Contains("VisitorsOnCampus", StringComparison.Ordinal));
        Assert.True(source.Contains("VehiclesToday", StringComparison.Ordinal));
        Assert.False(source.Contains(">1,248<", StringComparison.Ordinal));
        Assert.False(source.Contains(">11/12<", StringComparison.Ordinal));
    }

    [Fact]
    public void Dashboard_ShowsEightRecentMixedSecurityRows()
    {
        string source = ReadSource("CampusGuard.Web", "Components", "Pages", "Home.razor");

        Assert.True(source.Contains("Recent Security Activity", StringComparison.Ordinal));
        Assert.True(source.Contains(".Take(8)", StringComparison.Ordinal));
        Assert.True(source.Contains("RFID Verified · AI-assisted Face Match", StringComparison.Ordinal));
        Assert.True(source.Contains("Manual confirmation required", StringComparison.Ordinal));
    }

    [Fact]
    public void Dashboard_ProvidesSchematicZoneAndEightServiceStatusItems()
    {
        string source = ReadSource("CampusGuard.Web", "Components", "Pages", "Home.razor");

        Assert.True(source.Contains("Operational Zone Overview", StringComparison.Ordinal));
        Assert.True(source.Contains("Schematic view — not to geographic scale", StringComparison.Ordinal));
        Assert.True(source.Contains("Web Console", StringComparison.Ordinal));
        Assert.True(source.Contains("Vision Worker", StringComparison.Ordinal));
        Assert.True(source.Contains("Database", StringComparison.Ordinal));
        Assert.True(source.Contains("Event Hub", StringComparison.Ordinal));
        Assert.True(source.Contains("Camera Network", StringComparison.Ordinal));
        Assert.True(source.Contains("Evidence Storage", StringComparison.Ordinal));
        Assert.True(source.Contains("ANPR Engine", StringComparison.Ordinal));
        Assert.True(source.Contains("Facial Recognition", StringComparison.Ordinal));
    }

    [Fact]
    public void Shell_ProvidesOperatorGreetingPktTimeSearchAndSystemHealthLink()
    {
        string source = ReadSource("CampusGuard.Web", "Components", "Layout", "MainLayout.razor");

        Assert.True(source.Contains("Good Morning", StringComparison.Ordinal));
        Assert.True(source.Contains("Good Afternoon", StringComparison.Ordinal));
        Assert.True(source.Contains("Good Evening", StringComparison.Ordinal));
        Assert.True(source.Contains("PKT", StringComparison.Ordinal));
        Assert.True(source.Contains("Search people, vehicles, alerts or devices", StringComparison.Ordinal));
        Assert.True(source.Contains("href=\"system-health\"", StringComparison.Ordinal));
    }

    [Fact]
    public void ApprovedUiFiles_DoNotUseMiniatureOperationalText()
    {
        string[] files =
        {
            ReadSource("CampusGuard.Web", "Components", "Layout", "MainLayout.razor.css"),
            ReadSource("CampusGuard.Web", "Components", "Layout", "NavMenu.razor.css"),
            ReadSource("CampusGuard.Web", "Components", "Pages", "Home.razor.css")
        };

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
        string combined = string.Join("\n", new[]
        {
            ReadSource("CampusGuard.Web", "Components", "Layout", "MainLayout.razor"),
            ReadSource("CampusGuard.Web", "Components", "Layout", "NavMenu.razor"),
            ReadSource("CampusGuard.Web", "Components", "Pages", "Home.razor"),
            ReadSource("CampusGuard.Web", "Components", "Layout", "MainLayout.razor.css"),
            ReadSource("CampusGuard.Web", "Components", "Layout", "NavMenu.razor.css"),
            ReadSource("CampusGuard.Web", "Components", "Pages", "Home.razor.css")
        });

        Assert.False(combined.Contains("cdn.tailwindcss.com", StringComparison.OrdinalIgnoreCase));
        Assert.False(combined.Contains("fonts.googleapis.com", StringComparison.OrdinalIgnoreCase));
        Assert.False(combined.Contains("animate-pulse", StringComparison.OrdinalIgnoreCase));
        Assert.False(combined.Contains("animate-ping", StringComparison.OrdinalIgnoreCase));
        Assert.False(combined.Contains("@keyframes", StringComparison.OrdinalIgnoreCase));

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
