using System.Text.RegularExpressions;
using Xunit;

namespace CampusGuard.Tests;

public sealed class CameraObservationDemoPolishUiContractTests
{
    [Fact]
    public void CameraMatches_UsesAccurateCandidateKpiAndPresentationTitle()
    {
        string source = ReadSource("CampusGuard.Web", "Components", "Pages", "CameraMatches.razor");

        Assert.True(source.Contains("<PageTitle>Camera Observation Review | CampusGuard</PageTitle>", StringComparison.Ordinal));
        Assert.True(source.Contains("@KnownCandidateTodayCount.ToString(\"N0\")", StringComparison.Ordinal));
        Assert.True(source.Contains("Known Candidates", StringComparison.Ordinal));
        Assert.True(source.Contains("Enrolled identity proposed", StringComparison.Ordinal));
        Assert.False(source.Contains("<span>Known Matches</span>", StringComparison.Ordinal));
    }

    [Fact]
    public void CameraMatches_ExplainsRejectedAndReviewDecisionsWithoutChangingPolicy()
    {
        string source = ReadSource("CampusGuard.Web", "Components", "Pages", "CameraMatches.razor");

        Assert.True(source.Contains("md-decision-explanation", StringComparison.Ordinal));
        Assert.True(source.Contains("Decision reason", StringComparison.Ordinal));
        Assert.True(source.Contains("Restricted-area authorization policy denied this identity.", StringComparison.Ordinal));
        Assert.True(source.Contains("Liveness verification failed; possible photo or screen replay.", StringComparison.Ordinal));
        Assert.True(source.Contains("Camera observation only — no formal Entry / Exit transaction or door command was created.", StringComparison.Ordinal));
        Assert.True(source.Contains("DecisionReasonShort", StringComparison.Ordinal));
    }

    [Fact]
    public void CameraMatches_PreservesTenRecordPagingWithCompactReviewCards()
    {
        string source = ReadSource("CampusGuard.Web", "Components", "Pages", "CameraMatches.razor");
        string css = ReadSource("CampusGuard.Web", "wwwroot", "css", "campusguard-u23-camera-observations.css");

        Assert.True(source.Contains("private int _pageSize = 10;", StringComparison.Ordinal));
        Assert.True(source.Contains("<option value=\"10\">10</option>", StringComparison.Ordinal));
        Assert.True(css.Contains("min-height: 610px !important", StringComparison.Ordinal));
        Assert.True(css.Contains("min-height: 56px !important", StringComparison.Ordinal));
        Assert.True(css.Contains("md-feed-decision-reason", StringComparison.Ordinal));
    }

    [Fact]
    public void CameraObservationSearchAndShellFitStayReadableInBothThemes()
    {
        string css = ReadSource("CampusGuard.Web", "wwwroot", "css", "campusguard-u23-camera-observations.css");

        Assert.True(css.Contains(".md-search:focus-within", StringComparison.Ordinal));
        Assert.True(css.Contains("background: transparent !important", StringComparison.Ordinal));
        Assert.True(css.Contains("body:has(.md-page) .shell-greeting strong", StringComparison.Ordinal));
        Assert.True(css.Contains("body:has(.md-page) .username", StringComparison.Ordinal));
        Assert.True(css.Contains("max-width: 150px !important", StringComparison.Ordinal));
    }

    [Fact]
    public void CameraObservationPolish_RemainsStaticLocalAndReadable()
    {
        string css = ReadSource("CampusGuard.Web", "wwwroot", "css", "campusguard-u23-camera-observations.css");
        string app = ReadSource("CampusGuard.Web", "Components", "App.razor");

        Assert.True(app.Contains("campusguard-u23-camera-observations.css?v=ui3-20261028", StringComparison.Ordinal));
        Assert.False(css.Contains("@keyframes", StringComparison.OrdinalIgnoreCase));
        Assert.False(css.Contains("https://", StringComparison.OrdinalIgnoreCase));
        Assert.False(css.Contains("http://", StringComparison.OrdinalIgnoreCase));

        foreach (Match match in Regex.Matches(css, @"font-size:\s*(\d+)px", RegexOptions.IgnoreCase))
        {
            int size = int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            Assert.True(size >= 12, $"Found miniature U23.1 font-size: {size}px");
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
