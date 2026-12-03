using CampusGuard.Infrastructure.AI.Anpr;
using OpenCvSharp;

namespace CampusGuard.Tests;

public sealed class PlateRoiMappingIntegrityTests
{
    [Fact]
    public void NegativeDetectorCoordinatesAreClampedToRoi()
    {
        PlateDetectionRoiPlan plan = OfficePlan();
        var detection = Detection(
            new Point2f(-300, -150),
            new Point2f(-300, 120),
            new Point2f(240, 120),
            new Point2f(240, -150));

        PlateDetection mapped = PlateDetectionRoiPlanner.MapToFullFrame(
            detection, plan, 1920, 1080);

        Assert.Equal(plan.PixelRect.X, mapped.Box.X);
        Assert.Equal(plan.PixelRect.Y, mapped.Box.Y);
        Assert.True(PlateDetectionRoiPlanner.IsInsideMappedRoi(mapped, plan));
    }

    [Fact]
    public void DetectorOvershootIsClampedToRoiRightAndBottom()
    {
        PlateDetectionRoiPlan plan = OfficePlan();
        var detection = Detection(
            new Point2f(1500, 650),
            new Point2f(1500, 1100),
            new Point2f(1900, 1100),
            new Point2f(1900, 650));

        PlateDetection mapped = PlateDetectionRoiPlanner.MapToFullFrame(
            detection, plan, 1920, 1080);

        Assert.Equal(plan.PixelRect.Right, mapped.Box.Right);
        Assert.Equal(plan.PixelRect.Bottom, mapped.Box.Bottom);
        Assert.True(PlateDetectionRoiPlanner.IsInsideMappedRoi(mapped, plan));
    }

    [Fact]
    public void NormalMappedCandidateStaysInsideTightSearchBand()
    {
        PlateDetectionRoiPlan plan = OfficePlan();
        PlateDetection mapped = PlateDetectionRoiPlanner.MapToFullFrame(
            Detection(
                new Point2f(520, 380),
                new Point2f(520, 220),
                new Point2f(1120, 220),
                new Point2f(1120, 380)),
            plan,
            1920,
            1080);

        Assert.True(PlateDetectionRoiPlanner.IsInsideMappedRoi(mapped, plan));
        Assert.InRange(mapped.Box.X, plan.PixelRect.X, plan.PixelRect.Right - 1);
        Assert.InRange(mapped.Box.Y, plan.PixelRect.Y, plan.PixelRect.Bottom - 1);
    }

    [Fact]
    public void OutsideBoxFailsMappedRoiIntegrityCheck()
    {
        PlateDetectionRoiPlan plan = OfficePlan();
        var outside = new PlateDetection(
            new[]
            {
                new Point2f(500, 600),
                new Point2f(500, 550),
                new Point2f(760, 550),
                new Point2f(760, 600)
            },
            new Rect(500, 550, 260, 50),
            0.80f);

        Assert.False(PlateDetectionRoiPlanner.IsInsideMappedRoi(outside, plan));
    }

    [Fact]
    public void FullFramePlanDoesNotAlterDetection()
    {
        PlateDetectionRoiPlan plan = PlateDetectionRoiPlanner.Create(
            1920, 1080, new PlateDetectionRoi(Enabled: false));
        PlateDetection detection = Detection(
            new Point2f(200, 200),
            new Point2f(200, 150),
            new Point2f(400, 150),
            new Point2f(400, 200));

        PlateDetection mapped = PlateDetectionRoiPlanner.MapToFullFrame(
            detection, plan, 1920, 1080);

        Assert.Same(detection, mapped);
        Assert.True(PlateDetectionRoiPlanner.IsInsideMappedRoi(mapped, plan));
    }

    [Fact]
    public void MappingPreservesDetectorScore()
    {
        PlateDetectionRoiPlan plan = OfficePlan();
        PlateDetection mapped = PlateDetectionRoiPlanner.MapToFullFrame(
            Detection(
                new Point2f(300, 300),
                new Point2f(300, 180),
                new Point2f(900, 180),
                new Point2f(900, 300),
                score: 0.73f),
            plan,
            1920,
            1080);

        Assert.Equal(0.73f, mapped.Score);
    }

    private static PlateDetectionRoiPlan OfficePlan() =>
        PlateDetectionRoiPlanner.Create(
            1920,
            1080,
            new PlateDetectionRoi(
                Enabled: true,
                X: 0.38,
                Y: 0.52,
                Width: 0.28,
                Height: 0.24,
                Zoom: 3.0,
                ConfidenceThreshold: 0.35f));

    private static PlateDetection Detection(
        Point2f bottomLeft,
        Point2f topLeft,
        Point2f topRight,
        Point2f bottomRight,
        float score = 0.80f)
    {
        Point2f[] points = { bottomLeft, topLeft, topRight, bottomRight };
        float minX = points.Min(point => point.X);
        float minY = points.Min(point => point.Y);
        float maxX = points.Max(point => point.X);
        float maxY = points.Max(point => point.Y);
        var box = new Rect(
            (int)Math.Floor(minX),
            (int)Math.Floor(minY),
            Math.Max(1, (int)Math.Ceiling(maxX - minX)),
            Math.Max(1, (int)Math.Ceiling(maxY - minY)));

        return new PlateDetection(points, box, score);
    }
}
