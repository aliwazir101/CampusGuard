using System.Text.RegularExpressions;
using Xunit;

namespace CampusGuard.Tests;

public sealed class CameraObservationReviewUiContractTests
{
    [Fact]
    public void App_LoadsU23CameraObservationStylesAfterThemeFidelity()
    {
        string source = ReadSource("CampusGuard.Web", "Components", "App.razor");
        const string fidelity = "campusguard-u22-1-theme-fidelity.css?v=ui3-20261028";
        const string cameraObservations = "campusguard-u23-camera-observations.css?v=ui3-20261028";

        int fidelityIndex = source.IndexOf(fidelity, StringComparison.Ordinal);
        int cameraIndex = source.IndexOf(cameraObservations, StringComparison.Ordinal);

        Assert.True(fidelityIndex >= 0, "U22.1 theme-fidelity stylesheet is missing.");
        Assert.True(cameraIndex > fidelityIndex, "U23 camera-observation stylesheet must load after U22.1.");
        Assert.True(
            Regex.Matches(source, Regex.Escape(cameraObservations), RegexOptions.CultureInvariant).Count == 1,
            "U23 camera-observation stylesheet must be referenced exactly once.");
    }

    [Fact]
    public void CameraMatches_PreservesObservationAndFormalAccessSeparation()
    {
        string source = ReadSource("CampusGuard.Web", "Components", "Pages", "CameraMatches.razor");

        Assert.True(source.Contains("Camera Observation Review", StringComparison.Ordinal));
        Assert.True(source.Contains("These are <strong>not</strong> formal Entry / Exit access records", StringComparison.Ordinal));
        Assert.True(source.Contains("Observation Only", StringComparison.Ordinal));
        Assert.True(source.Contains("Face Access", StringComparison.Ordinal));
        Assert.False(source.Contains("Camera Observation Entry", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void CameraMatches_UsesSecurityPriorityAndTenRecordReviewPages()
    {
        string source = ReadSource("CampusGuard.Web", "Components", "Pages", "CameraMatches.razor");

        Assert.True(source.Contains("<option value=\"Security\">Security Priority</option>", StringComparison.Ordinal));
        Assert.True(source.Contains("private string _sortOrder = \"Security\";", StringComparison.Ordinal));
        Assert.True(source.Contains("private int _pageSize = 10;", StringComparison.Ordinal));
        Assert.True(source.Contains("<option value=\"10\">10</option>", StringComparison.Ordinal));
        Assert.True(source.Contains("<option value=\"20\">20</option>", StringComparison.Ordinal));
        Assert.True(source.Contains("<option value=\"50\">50</option>", StringComparison.Ordinal));
        Assert.True(source.Contains("OrderByDescending(SecurityPriority)", StringComparison.Ordinal));
        Assert.True(source.Contains("if (IsWatchlist(item)) return 4;", StringComparison.Ordinal));
        Assert.True(source.Contains("if (!item.IsMatch) return 3;", StringComparison.Ordinal));
    }

    [Fact]
    public void CameraMatches_KeepsDateTimeEvidenceAndWatchlistReviewControls()
    {
        string source = ReadSource("CampusGuard.Web", "Components", "Pages", "CameraMatches.razor");

        Assert.True(source.Contains("type=\"date\"", StringComparison.Ordinal));
        Assert.True(source.Contains("type=\"time\"", StringComparison.Ordinal));
        Assert.True(source.Contains("BLACKLISTED PERSON DETECTED", StringComparison.Ordinal));
        Assert.True(source.Contains("HIGH PRIORITY", StringComparison.Ordinal));
        Assert.True(source.Contains("View Capture", StringComparison.Ordinal));
        Assert.True(source.Contains("View Profile", StringComparison.Ordinal));
        Assert.True(source.Contains("Evidence Clip", StringComparison.Ordinal));
        Assert.True(source.Contains("md-modal-backdrop", StringComparison.Ordinal));
    }

    [Fact]
    public void CameraObservationStyles_AreThemeAwareReadableStaticAndLocal()
    {
        string css = ReadSource("CampusGuard.Web", "wwwroot", "css", "campusguard-u23-camera-observations.css");

        Assert.True(css.Contains("html[data-theme=\"light\"] body .md-page", StringComparison.Ordinal));
        Assert.True(css.Contains("html[data-theme=\"dark\"] body .md-page", StringComparison.Ordinal));
        Assert.True(css.Contains(".md-feed-item.status-watchlist", StringComparison.Ordinal));
        Assert.True(css.Contains("grid-template-columns: minmax(455px, .92fr) minmax(0, 1.28fr)", StringComparison.Ordinal));
        Assert.True(css.Contains("animation: none !important", StringComparison.Ordinal));
        Assert.True(css.Contains("transition: none !important", StringComparison.Ordinal));
        Assert.False(css.Contains("@keyframes", StringComparison.OrdinalIgnoreCase));
        Assert.False(css.Contains("http://", StringComparison.OrdinalIgnoreCase));
        Assert.False(css.Contains("https://", StringComparison.OrdinalIgnoreCase));

        foreach (Match match in Regex.Matches(css, @"font-size:\s*(\d+)px", RegexOptions.IgnoreCase))
        {
            int size = int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            Assert.True(size >= 12, $"Found miniature U23 font-size: {size}px");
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
