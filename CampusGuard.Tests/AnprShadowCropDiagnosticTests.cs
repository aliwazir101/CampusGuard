using CampusGuard.VisionWorker.Diagnostics;
using CampusGuard.VisionWorker.Pipeline;
using OpenCvSharp;

namespace CampusGuard.Tests;

public class AnprShadowCropDiagnosticTests
{
    [Fact]
    public void FirstObservationPasses()
    {
        var gate = new AnprShadowCropDiagnosticGate();
        Assert.True(gate.TryPass("Office", Utc(0), 2));
    }

    [Fact]
    public void ObservationInsideIntervalIsSuppressed()
    {
        var gate = new AnprShadowCropDiagnosticGate();
        Assert.True(gate.TryPass("Office", Utc(0), 2));
        Assert.False(gate.TryPass("Office", Utc(1), 2));
    }

    [Fact]
    public void ObservationAtIntervalBoundaryPasses()
    {
        var gate = new AnprShadowCropDiagnosticGate();
        Assert.True(gate.TryPass("Office", Utc(0), 2));
        Assert.True(gate.TryPass("Office", Utc(2), 2));
    }

    [Fact]
    public void CamerasHaveIndependentIntervals()
    {
        var gate = new AnprShadowCropDiagnosticGate();
        Assert.True(gate.TryPass("Office", Utc(0), 5));
        Assert.True(gate.TryPass("Main Gate", Utc(1), 5));
        Assert.False(gate.TryPass("Office", Utc(1), 5));
    }

    [Fact]
    public void ZeroIntervalAllowsEveryObservation()
    {
        var gate = new AnprShadowCropDiagnosticGate();
        Assert.True(gate.TryPass("Office", Utc(0), 0));
        Assert.True(gate.TryPass("Office", Utc(0), 0));
    }

    [Fact]
    public void ClockRegressionStartsFreshInterval()
    {
        var gate = new AnprShadowCropDiagnosticGate();
        Assert.True(gate.TryPass("Office", Utc(10), 5));
        Assert.True(gate.TryPass("Office", Utc(2), 5));
    }

    [Fact]
    public void ResetAllowsImmediateObservation()
    {
        var gate = new AnprShadowCropDiagnosticGate();
        Assert.True(gate.TryPass("Office", Utc(0), 10));
        gate.Reset("Office");
        Assert.True(gate.TryPass("Office", Utc(1), 10));
    }

    [Fact]
    public void CropClampKeepsRectangleInsideFrame()
    {
        Rect result = AnprShadowCropDiagnostics.Clamp(
            new Rect(-10, -5, 80, 40),
            frameWidth: 50,
            frameHeight: 30);

        Assert.Equal(new Rect(0, 0, 50, 30), result);
    }

    [Fact]
    public void CropClampRejectsRectangleOutsideFrame()
    {
        Rect result = AnprShadowCropDiagnostics.Clamp(
            new Rect(100, 100, 20, 20),
            frameWidth: 50,
            frameHeight: 30);

        Assert.Equal(new Rect(), result);
    }

    private static DateTime Utc(int seconds) =>
        new(2026, 7, 25, 20, 0, seconds, DateTimeKind.Utc);
}
