using System.Text;
using CampusGuard.Infrastructure.AI.Anpr;
using CampusGuard.VisionWorker.Configuration;
using CampusGuard.VisionWorker.Pipeline;
using Microsoft.Extensions.Configuration;

namespace CampusGuard.Tests;

public sealed class AnprCameraRoiResolverTests
{
    [Fact]
    public void ExactCameraNameWins()
    {
        var configured = new Dictionary<string, AnprRoiRegion>
        {
            ["Office"] = Region(0.30),
            ["*"] = Region(0.10)
        };

        ResolvedAnprCameraRoi? result = AnprCameraRoiResolver.Resolve(
            "Office",
            configured);

        Assert.NotNull(result);
        Assert.Equal("Office", result.MatchKey);
        Assert.Equal(0.30, result.Region.X, 3);
    }

    [Fact]
    public void ShortNameMatchesDecoratedRuntimeLabel()
    {
        var configured = new Dictionary<string, AnprRoiRegion>
        {
            ["Office"] = Region(0.30)
        };

        ResolvedAnprCameraRoi? result = AnprCameraRoiResolver.Resolve(
            "Office [Group: Main Gates | Bldg: OFFICE]",
            configured);

        Assert.NotNull(result);
        Assert.Equal("Office", result.MatchKey);
    }

    [Fact]
    public void WildcardIsUsedOnlyWhenCameraHasNoSpecificEntry()
    {
        var configured = new Dictionary<string, AnprRoiRegion>
        {
            ["Office"] = Region(0.30),
            ["*"] = Region(0.15)
        };

        ResolvedAnprCameraRoi? result = AnprCameraRoiResolver.Resolve(
            "Parking Lane",
            configured);

        Assert.NotNull(result);
        Assert.Equal("*", result.MatchKey);
        Assert.Equal(0.15, result.Region.X, 3);
    }

    [Fact]
    public void DisabledCameraRegionDoesNotActivate()
    {
        var configured = new Dictionary<string, AnprRoiRegion>
        {
            ["Office"] = new AnprRoiRegion { Enabled = false }
        };

        Assert.Null(AnprCameraRoiResolver.Resolve("Office", configured));
    }

    // ---- OPS-2: by camera Id, nothing by default ------------------------------

    [Fact]
    public void RecognitionDefaults_GiveNoCameraAPlateSearchArea()
    {
        var settings = new RecognitionSettings();

        Assert.Empty(settings.AnprCameraRoiById);
        Assert.Empty(settings.AnprCameraRoi);
        foreach (string name in new[] { "Office", "Office [Group: Main Gates]", "ANPR [Group: Hostels]", "Main Gate" })
            Assert.Null(AnprCameraRoiResolver.Resolve(2, name, settings.AnprCameraRoiById, settings.AnprCameraRoi));
    }

    [Fact]
    public void IdEntryWinsOverNameAndWildcard()
    {
        var byId = new Dictionary<string, AnprRoiRegion> { ["2"] = Region(0.20) };
        var byName = new Dictionary<string, AnprRoiRegion>(StringComparer.OrdinalIgnoreCase)
        {
            ["ANPR"] = Region(0.30),
            ["*"] = Region(0.10)
        };

        ResolvedAnprCameraRoi? result = AnprCameraRoiResolver.Resolve(2, "ANPR [Group: Hostels]", byId, byName);

        Assert.NotNull(result);
        Assert.Equal("Id 2", result.MatchKey);
        Assert.Equal(0.20, result.Region.X, 3);
    }

    [Fact]
    public void DisabledIdEntry_TurnsTheAreaOff_EvenWithANameEntry()
    {
        var byId = new Dictionary<string, AnprRoiRegion> { ["2"] = new AnprRoiRegion { Enabled = false } };
        var byName = new Dictionary<string, AnprRoiRegion>(StringComparer.OrdinalIgnoreCase)
        {
            ["ANPR"] = Region(0.30),
            ["*"] = Region(0.10)
        };

        Assert.Null(AnprCameraRoiResolver.Resolve(2, "ANPR [Group: Hostels]", byId, byName));
    }

    [Fact]
    public void WithoutAnIdEntry_TheNameRulesApply()
    {
        var byId = new Dictionary<string, AnprRoiRegion> { ["7"] = Region(0.20) };
        var byName = new Dictionary<string, AnprRoiRegion>(StringComparer.OrdinalIgnoreCase) { ["ANPR"] = Region(0.30) };

        ResolvedAnprCameraRoi? other = AnprCameraRoiResolver.Resolve(2, "ANPR [Group: Hostels]", byId, byName);
        ResolvedAnprCameraRoi? unknownId = AnprCameraRoiResolver.Resolve(0, "ANPR [Group: Hostels]", byId, byName);

        Assert.Equal("ANPR", other?.MatchKey);
        Assert.Equal("ANPR", unknownId?.MatchKey);
        Assert.Null(AnprCameraRoiResolver.Resolve(3, "Main Gate", byId, byName));
    }

    [Fact]
    public void IdKeysAreWholeNumbersAboveZero_OthersAreReportedAndIgnored()
    {
        var byId = new Dictionary<string, AnprRoiRegion>
        {
            [" 2 "] = Region(0.21),
            ["02"] = Region(0.22),
            ["ANPR"] = Region(0.23),
            ["-3"] = Region(0.24),
            ["3.0"] = Region(0.25),
            ["0"] = Region(0.26),
        };
        var byName = new Dictionary<string, AnprRoiRegion> { ["Gate"] = Region(0.30) };

        var (warnings, deprecations) = AnprCameraRoiResolver.Check(byId, byName);

        Assert.Equal(0.21, AnprCameraRoiResolver.Resolve(2, "x", byId, null)!.Region.X, 3); // first matching key
        Assert.Null(AnprCameraRoiResolver.Resolve(3, "x", byId, null));
        Assert.Equal(5, warnings.Count);
        Assert.Contains(warnings, w => w.Contains("camera Id 2 twice ('02')"));
        foreach (string bad in new[] { "ANPR", "-3", "3.0", "0" })
            Assert.Contains(warnings, w => w.Contains($"has the key '{bad}', which is not a camera Id"));
        string note = Assert.Single(deprecations);
        Assert.Contains("RecognitionSettings:AnprCameraRoi['Gate'] is keyed by camera name", note);
        Assert.Contains("RecognitionSettings:AnprCameraRoiById", note);
    }

    [Fact]
    public void UnmatchedIds_AreIdKeysNoLoadedCameraHas()
    {
        var byId = new Dictionary<string, AnprRoiRegion> { ["2"] = Region(0.2), ["9"] = Region(0.2), ["x"] = Region(0.2) };

        Assert.Equal(new[] { 9 }, AnprCameraRoiResolver.UnmatchedIds(byId, new[] { 1, 2 }));
        Assert.Empty(AnprCameraRoiResolver.UnmatchedIds(null, new[] { 1 }));
    }

    // ---- The U20.7 calibration, kept in docs/DEPLOYMENT.md as a starting point ----

    [Fact]
    public void DocumentedCalibration_BindsFromWorkerJson_AndResolvesForTheCameraId()
    {
        RecognitionSettings settings = DocumentedSettings(cameraId: 2);

        ResolvedAnprCameraRoi? result = AnprCameraRoiResolver.Resolve(
            2, "ANPR [Group: Hostels]", settings.AnprCameraRoiById, settings.AnprCameraRoi);

        Assert.NotNull(result);
        Assert.Equal("Id 2", result.MatchKey);
        AnprRoiRegion region = result.Region;
        Assert.True(region.Enabled);
        Assert.Equal(0.30, region.X, 3);
        Assert.Equal(0.28, region.Y, 3);
        Assert.Equal(0.27, region.W, 3);
        Assert.Equal(0.30, region.H, 3);
        Assert.Equal(3.0, region.Zoom, 3);
        Assert.Equal(0.35, region.DetectorConfidenceThreshold, 3);
        Assert.Null(AnprCameraRoiResolver.Resolve(1, "Main Gate", settings.AnprCameraRoiById, settings.AnprCameraRoi));
    }

    [Fact]
    public void DocumentedCalibration_MapsToObservedFourMegapixelBand()
    {
        PlateDetectionRoiPlan plan = Plan(DocumentedRegion(), 2688, 1520);

        Assert.True(plan.Applied);
        Assert.Equal(806, plan.PixelRect.X);
        Assert.Equal(425, plan.PixelRect.Y);
        Assert.Equal(727, plan.PixelRect.Width);
        Assert.Equal(457, plan.PixelRect.Height);
        Assert.Equal(2181, plan.DetectionWidth);
        Assert.Equal(1371, plan.DetectionHeight);
        Assert.Equal(0.35f, plan.ConfidenceThreshold!.Value);
    }

    [Fact]
    public void DocumentedCalibration_RemainsResolutionIndependentAtFullHd()
    {
        PlateDetectionRoiPlan plan = Plan(DocumentedRegion(), 1920, 1080);

        Assert.True(plan.Applied);
        Assert.Equal(576, plan.PixelRect.X);
        Assert.Equal(302, plan.PixelRect.Y);
        Assert.Equal(519, plan.PixelRect.Width);
        Assert.Equal(325, plan.PixelRect.Height);
        Assert.Equal(1557, plan.DetectionWidth);
        Assert.Equal(975, plan.DetectionHeight);
    }

    [Fact]
    public void ObservedCzp275CentreFallsInsideDocumentedCalibration()
    {
        AnprRoiRegion region = DocumentedRegion();

        const double observedPlateCentreX = 0.435;
        const double observedPlateCentreY = 0.412;

        Assert.InRange(observedPlateCentreX, region.X, region.X + region.W);
        Assert.InRange(observedPlateCentreY, region.Y, region.Y + region.H);
    }

    /// <summary>
    /// The worker.json fragment in docs/DEPLOYMENT.md (the fenced json block with
    /// AnprCameraRoiById), its "&lt;camera Id&gt;" placeholder filled in, bound the way
    /// the Worker binds RecognitionSettings.
    /// </summary>
    private static RecognitionSettings DocumentedSettings(int cameraId)
    {
        string doc = File.ReadAllText(Path.Combine(RepoRoot(), "docs", "DEPLOYMENT.md")).Replace("\r\n", "\n");
        string[] blocks = doc.Split("```json\n").Skip(1).Select(b => b[..b.IndexOf("```", StringComparison.Ordinal)]).ToArray();
        string block = Assert.Single(blocks, b => b.Contains("\"AnprCameraRoiById\"", StringComparison.Ordinal));
        Assert.Contains("\"<camera Id>\"", block);
        string json = block.Replace("\"<camera Id>\"", $"\"{cameraId}\"");

        var configuration = new ConfigurationBuilder()
            .AddJsonStream(new MemoryStream(Encoding.UTF8.GetBytes(json)))
            .Build();
        var settings = new RecognitionSettings();
        configuration.GetSection("RecognitionSettings").Bind(settings);
        return settings;
    }

    private static AnprRoiRegion DocumentedRegion() => Assert.Single(DocumentedSettings(2).AnprCameraRoiById).Value;

    private static PlateDetectionRoiPlan Plan(
        AnprRoiRegion region,
        int width,
        int height) =>
        PlateDetectionRoiPlanner.Create(
            width,
            height,
            new PlateDetectionRoi(
                region.Enabled,
                region.X,
                region.Y,
                region.W,
                region.H,
                region.Zoom,
                (float)region.DetectorConfidenceThreshold));

    private static AnprRoiRegion Region(double x) =>
        new()
        {
            Enabled = true,
            X = x,
            Y = 0.40,
            W = 0.50,
            H = 0.50,
            Zoom = 2,
            DetectorConfidenceThreshold = 0.45
        };

    private static string RepoRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null && !File.Exists(Path.Combine(current.FullName, "CampusGuard.slnx")))
            current = current.Parent;
        Assert.NotNull(current);
        return current!.FullName;
    }
}
