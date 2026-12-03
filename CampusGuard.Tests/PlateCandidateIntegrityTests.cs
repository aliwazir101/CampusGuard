using CampusGuard.Infrastructure.AI.Anpr;
using OpenCvSharp;

namespace CampusGuard.Tests;

public sealed class PlateCandidateIntegrityTests
{
    private static PlateDetection Detection(Rect box, float score = 0.75f) =>
        new(Corners(box), box, score);

    private static Point2f[] Corners(Rect box) =>
        new[]
        {
            new Point2f(box.X, box.Bottom),
            new Point2f(box.X, box.Y),
            new Point2f(box.Right, box.Y),
            new Point2f(box.Right, box.Bottom)
        };

    [Fact]
    public void AcceptsNormalClosePlateAt1080p()
    {
        var result = PlateCandidateIntegrity.Evaluate(
            1920, 1080, Detection(new Rect(710, 650, 360, 105)));

        Assert.True(result.Accepted);
        Assert.Equal(PlateCandidateRejectionReason.None, result.Reason);
    }

    [Fact]
    public void AcceptsSmallDistantPlateAt1080p()
    {
        var result = PlateCandidateIntegrity.Evaluate(
            1920, 1080, Detection(new Rect(880, 590, 105, 28)));

        Assert.True(result.Accepted);
    }

    [Fact]
    public void RejectsObserved789By268WallSkyCrop()
    {
        var result = PlateCandidateIntegrity.Evaluate(
            1920, 1080, Detection(new Rect(0, 60, 789, 268)));

        Assert.False(result.Accepted);
        Assert.Equal(PlateCandidateRejectionReason.TooTall, result.Reason);
    }

    [Fact]
    public void RejectsObserved698By253WallSkyCrop()
    {
        var result = PlateCandidateIntegrity.Evaluate(
            1920, 1080, Detection(new Rect(10, 70, 698, 253)));

        Assert.False(result.Accepted);
        Assert.Equal(PlateCandidateRejectionReason.TooTall, result.Reason);
    }

    [Fact]
    public void RejectsCandidateWiderThanConfiguredFrameRatio()
    {
        var result = PlateCandidateIntegrity.Evaluate(
            1920, 1080, Detection(new Rect(100, 500, 900, 120)));

        Assert.False(result.Accepted);
        Assert.Equal(PlateCandidateRejectionReason.TooWide, result.Reason);
    }

    [Fact]
    public void RejectsExcessiveFrameAreaEvenWhenHeightAndWidthPass()
    {
        var result = PlateCandidateIntegrity.Evaluate(
            1920, 1080, Detection(new Rect(400, 600, 600, 180)));

        Assert.False(result.Accepted);
        Assert.Equal(PlateCandidateRejectionReason.ExcessiveFrameArea, result.Reason);
    }

    [Fact]
    public void RejectsCandidateAboveConfiguredVerticalRoi()
    {
        var result = PlateCandidateIntegrity.Evaluate(
            1920, 1080, Detection(new Rect(600, 40, 300, 80)));

        Assert.False(result.Accepted);
        Assert.Equal(PlateCandidateRejectionReason.AboveConfiguredRoi, result.Reason);
    }

    [Fact]
    public void RejectsTinyCandidateBeforeOcr()
    {
        var result = PlateCandidateIntegrity.Evaluate(
            1920, 1080, Detection(new Rect(900, 600, 30, 10)));

        Assert.False(result.Accepted);
        Assert.Equal(PlateCandidateRejectionReason.TooSmall, result.Reason);
    }

    [Fact]
    public void RejectsImplausiblyNarrowCandidate()
    {
        var result = PlateCandidateIntegrity.Evaluate(
            1920, 1080, Detection(new Rect(900, 600, 70, 80)));

        Assert.False(result.Accepted);
        Assert.Equal(PlateCandidateRejectionReason.ImplausibleAspectRatio, result.Reason);
    }

    [Fact]
    public void RejectsCollapsedPerspectiveQuad()
    {
        Rect box = new(800, 600, 240, 70);
        Point2f point = new(820, 620);
        var detection = new PlateDetection(
            new[] { point, point, point, point },
            box,
            0.80f);

        var result = PlateCandidateIntegrity.Evaluate(1920, 1080, detection);

        Assert.False(result.Accepted);
        Assert.Equal(PlateCandidateRejectionReason.InvalidCornerGeometry, result.Reason);
    }

    [Fact]
    public void DisabledGatePreservesLegacyCandidate()
    {
        var options = new PlateCandidateIntegrityOptions(Enabled: false);
        var result = PlateCandidateIntegrity.Evaluate(
            1920,
            1080,
            Detection(new Rect(0, 0, 900, 300)),
            options);

        Assert.True(result.Accepted);
    }

    [Fact]
    public void VerticalRoiCanBeDisabledForUnusualInstallation()
    {
        var options = new PlateCandidateIntegrityOptions(
            MinimumCenterYRatio: 0.0);
        var result = PlateCandidateIntegrity.Evaluate(
            1920,
            1080,
            Detection(new Rect(700, 60, 260, 70)),
            options);

        Assert.True(result.Accepted);
    }
}
