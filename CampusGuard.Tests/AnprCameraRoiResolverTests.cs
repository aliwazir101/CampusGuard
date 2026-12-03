using CampusGuard.Infrastructure.AI.Anpr;
using CampusGuard.VisionWorker.Configuration;
using CampusGuard.VisionWorker.Pipeline;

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

    [Fact]
    public void RecognitionDefaultsContainCalibratedOfficeRoi()
    {
        var settings = new RecognitionSettings();
        AnprRoiRegion region = settings.AnprCameraRoi["Office"];

        Assert.True(region.Enabled);
        Assert.Equal(0.30, region.X, 3);
        Assert.Equal(0.28, region.Y, 3);
        Assert.Equal(0.27, region.W, 3);
        Assert.Equal(0.30, region.H, 3);
        Assert.Equal(3.0, region.Zoom, 3);
        Assert.Equal(0.35, region.DetectorConfidenceThreshold, 3);
    }

    [Fact]
    public void RecalibratedOfficeRoiMapsToObservedFourMegapixelBand()
    {
        AnprRoiRegion region = new RecognitionSettings().AnprCameraRoi["Office"];
        PlateDetectionRoiPlan plan = Plan(region, 2688, 1520);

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
    public void RecalibratedOfficeRoiRemainsResolutionIndependentAtFullHd()
    {
        AnprRoiRegion region = new RecognitionSettings().AnprCameraRoi["Office"];
        PlateDetectionRoiPlan plan = Plan(region, 1920, 1080);

        Assert.True(plan.Applied);
        Assert.Equal(576, plan.PixelRect.X);
        Assert.Equal(302, plan.PixelRect.Y);
        Assert.Equal(519, plan.PixelRect.Width);
        Assert.Equal(325, plan.PixelRect.Height);
        Assert.Equal(1557, plan.DetectionWidth);
        Assert.Equal(975, plan.DetectionHeight);
    }

    [Fact]
    public void ObservedCzp275CentreFallsInsideRecalibratedOfficeRoi()
    {
        AnprRoiRegion region = new RecognitionSettings().AnprCameraRoi["Office"];

        const double observedPlateCentreX = 0.435;
        const double observedPlateCentreY = 0.412;

        Assert.InRange(observedPlateCentreX, region.X, region.X + region.W);
        Assert.InRange(observedPlateCentreY, region.Y, region.Y + region.H);
    }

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
}
