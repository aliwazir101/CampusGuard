using CampusGuard.Infrastructure.AI.Anpr;
using OpenCvSharp;

namespace CampusGuard.Tests;

public sealed class PlateDetectionRoiTests
{
    [Fact]
    public void DisabledRoiUsesFullFrame()
    {
        PlateDetectionRoiPlan plan = PlateDetectionRoiPlanner.Create(
            1920,
            1080,
            new PlateDetectionRoi(Enabled: false));

        Assert.False(plan.Applied);
        Assert.Equal(new Rect(0, 0, 1920, 1080), plan.PixelRect);
    }

    [Fact]
    public void OfficeRoiCreatesExpected1080pPlan()
    {
        PlateDetectionRoiPlan plan = PlateDetectionRoiPlanner.Create(
            1920,
            1080,
            OfficeRoi());

        Assert.True(plan.Applied);
        Assert.Equal(new Rect(729, 561, 539, 260), plan.PixelRect);
        Assert.Equal(1617, plan.DetectionWidth);
        Assert.Equal(780, plan.DetectionHeight);
        Assert.Equal(3.0, plan.ScaleX, 3);
        Assert.Equal(3.0, plan.ScaleY, 3);
        Assert.Equal(0.35f, plan.ConfidenceThreshold);
    }

    [Fact]
    public void RoiIsClampedInsideFrame()
    {
        PlateDetectionRoiPlan plan = PlateDetectionRoiPlanner.Create(
            1920,
            1080,
            new PlateDetectionRoi(
                X: 0.90,
                Y: 0.80,
                Width: 0.50,
                Height: 0.50,
                Zoom: 1));

        Assert.True(plan.Applied);
        Assert.Equal(new Rect(1728, 864, 192, 216), plan.PixelRect);
    }

    [Fact]
    public void ZoomIsLimitedToFourTimes()
    {
        PlateDetectionRoiPlan plan = PlateDetectionRoiPlanner.Create(
            1000,
            500,
            new PlateDetectionRoi(
                X: 0.10,
                Y: 0.10,
                Width: 0.50,
                Height: 0.50,
                Zoom: 10));

        Assert.True(plan.Applied);
        Assert.Equal(2000, plan.DetectionWidth);
        Assert.Equal(1000, plan.DetectionHeight);
    }

    [Fact]
    public void DetectorThresholdIsSafelyClamped()
    {
        PlateDetectionRoiPlan plan = PlateDetectionRoiPlanner.Create(
            1000,
            500,
            new PlateDetectionRoi(
                X: 0.10,
                Y: 0.10,
                Width: 0.50,
                Height: 0.50,
                ConfidenceThreshold: 0.01f));

        Assert.Equal(0.05f, plan.ConfidenceThreshold);
    }

    [Fact]
    public void DetectionCoordinatesMapBackToFullFrame()
    {
        PlateDetectionRoiPlan plan = PlateDetectionRoiPlanner.Create(
            1920,
            1080,
            OfficeRoi());
        var detection = new PlateDetection(
            new[]
            {
                new Point2f(200, 180),
                new Point2f(200, 100),
                new Point2f(500, 100),
                new Point2f(500, 180)
            },
            new Rect(200, 100, 300, 80),
            0.80f);

        PlateDetection mapped = PlateDetectionRoiPlanner.MapToFullFrame(
            detection,
            plan,
            1920,
            1080);

        Assert.Equal(new Rect(795, 594, 101, 27), mapped.Box);
        Assert.InRange(Math.Abs(mapped.Corners[0].X - 795.667f), 0, 0.001f);
        Assert.InRange(Math.Abs(mapped.Corners[0].Y - 621.000f), 0, 0.001f);
        Assert.InRange(Math.Abs(mapped.Corners[2].X - 895.667f), 0, 0.001f);
        Assert.InRange(Math.Abs(mapped.Corners[2].Y - 594.333f), 0, 0.001f);
    }

    [Fact]
    public void CollapsedRoiFallsBackToFullFrame()
    {
        PlateDetectionRoiPlan plan = PlateDetectionRoiPlanner.Create(
            1920,
            1080,
            new PlateDetectionRoi(
                X: 0.99,
                Y: 0.99,
                Width: 0.001,
                Height: 0.001));

        Assert.False(plan.Applied);
        Assert.True(plan.Detail.Contains("collapses", StringComparison.OrdinalIgnoreCase));
    }

    private static PlateDetectionRoi OfficeRoi() =>
        new(
            Enabled: true,
            X: 0.38,
            Y: 0.52,
            Width: 0.28,
            Height: 0.24,
            Zoom: 3.0,
            ConfidenceThreshold: 0.35f);
}
