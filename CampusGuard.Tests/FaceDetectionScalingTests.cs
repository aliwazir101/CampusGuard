using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Infrastructure.AI;
using OpenCvSharp;

namespace CampusGuard.Tests;

/// <summary>
/// PERF-1: detector input sizing and box mapping from a downscaled detection
/// input back to full-frame pixels (pure helper), plus the real YuNet
/// detector's input-size selection, legacy equivalence and per-size cache.
/// Synthetic frames only.
/// </summary>
public sealed class FaceDetectionScalingTests
{
    private static string Model => Path.Combine(AppContext.BaseDirectory, "AI", "yunet.onnx");

    // ---- ResolveInputSize ---------------------------------------------------

    [Theory]
    [InlineData(2688, 1520, 1280, 1280, 724)]
    [InlineData(2688, 1520, 960, 960, 543)]
    [InlineData(2688, 1520, 640, 640, 362)]
    [InlineData(1280, 720, 960, 960, 540)]
    [InlineData(1280, 720, 640, 640, 360)]
    [InlineData(1919, 1079, 960, 960, 540)] // odd source dimensions
    [InlineData(720, 1280, 640, 360, 640)]  // portrait: the long side is the height
    public void ResolveInputSize_FitsLongSidePreservingAspect(int fw, int fh, int cap, int ew, int eh)
    {
        Assert.Equal((ew, eh), FaceDetectionScaling.ResolveInputSize(fw, fh, cap));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-640)]
    [InlineData(1280)]
    [InlineData(1281)]
    [InlineData(int.MaxValue)]
    public void ResolveInputSize_ZeroNegativeOrNotSmallerThanFrame_MeansFullResolution(int cap)
    {
        Assert.Equal((1280, 720), FaceDetectionScaling.ResolveInputSize(1280, 720, cap));
    }

    [Fact]
    public void ResolveInputSize_NeverProducesZeroPixels()
    {
        Assert.Equal((320, 1), FaceDetectionScaling.ResolveInputSize(10000, 1, 320));
        Assert.Equal((0, 0), FaceDetectionScaling.ResolveInputSize(0, 0, 320));
    }

    // ---- MapToFrame: no downscale reproduces the legacy detector ----------------

    [Fact]
    public void MapToFrame_NoDownscale_ReproducesLegacyTruncation()
    {
        var landmarks = Points((1, 2));
        var mapped = FaceDetectionScaling.MapToFrame(10.6f, 20.7f, 30.9f, 40.2f, .91f, landmarks, 1280, 720, 1280, 720);

        Assert.NotNull(mapped);
        Assert.Equal(new FaceRect(10, 20, 30, 40), mapped!.Box);
        Assert.Equal(.91f, mapped.Score);
        Assert.Same(landmarks, mapped.Landmarks); // untouched, as before
    }

    [Theory]
    [InlineData(-5.5f, -3.2f, 50f, 60f, 0, 0, 45, 57)]       // top-left overflow: x=(int)-5.5=-5 -> 0, right=45
    [InlineData(1270.9f, 700.4f, 50f, 50f, 1270, 700, 10, 20)] // bottom-right overflow clamps to the frame
    [InlineData(1300f, 50f, 10f, 10f, 1279, 50, 1, 10)]       // fully outside: legacy keeps a 1 px sliver
    public void MapToFrame_NoDownscale_ClampsExactlyLikeLegacy(
        float x, float y, float w, float h, int ex, int ey, int ew, int eh)
    {
        var mapped = FaceDetectionScaling.MapToFrame(x, y, w, h, .9f, Points(), 1280, 720, 1280, 720);
        Assert.NotNull(mapped);
        Assert.Equal(new FaceRect(ex, ey, ew, eh), mapped!.Box);
    }

    [Theory]
    [InlineData(100f, 100f, 0f, 0f)]
    [InlineData(100f, 100f, -5f, 20f)]
    [InlineData(100f, 100f, 20f, 0.5f)]
    public void MapToFrame_NoDownscale_EmptyBoxIsDropped(float x, float y, float w, float h)
    {
        Assert.Null(FaceDetectionScaling.MapToFrame(x, y, w, h, .9f, Points(), 1280, 720, 1280, 720));
    }

    // ---- MapToFrame: downscaled input -----------------------------------------

    [Fact]
    public void MapToFrame_Downscaled_ScalesCornersAndLandmarksByPerAxisFactors()
    {
        // Office: 2688x1520 detected at 1280x724 -> sx = 2.1, sy = 2.09945
        var mapped = FaceDetectionScaling.MapToFrame(100f, 50f, 40f, 40f, .85f, Points((120, 70)), 1280, 724, 2688, 1520);

        Assert.NotNull(mapped);
        Assert.Equal(new FaceRect(210, 105, 84, 84), mapped!.Box);
        Assert.Equal(.85f, mapped.Score);
        Assert.Equal(252f, mapped.Landmarks[0].X, 2);
        Assert.Equal(146.96f, mapped.Landmarks[0].Y, 1);
    }

    [Fact]
    public void MapToFrame_Downscaled_ClampsAtTheFrameEdge()
    {
        var mapped = FaceDetectionScaling.MapToFrame(1250f, 700f, 60f, 60f, .9f, Points(), 1280, 724, 2688, 1520);
        Assert.NotNull(mapped);
        Assert.Equal(new FaceRect(2625, 1470, 63, 50), mapped!.Box);
    }

    [Fact]
    public void MapToFrame_Downscaled_OddFactors_FarCornerLandsOnTheFrameCorner()
    {
        var mapped = FaceDetectionScaling.MapToFrame(0f, 0f, 639f, 359f, .9f, Points((639, 359)), 639, 359, 1279, 719);
        Assert.NotNull(mapped);
        Assert.Equal(new FaceRect(0, 0, 1279, 719), mapped!.Box);
        Assert.Equal(1279f, mapped.Landmarks[0].X, 3);
        Assert.Equal(719f, mapped.Landmarks[0].Y, 3);
    }

    [Fact]
    public void MapToFrame_Downscaled_SubPixelBoxIsDropped()
    {
        Assert.Null(FaceDetectionScaling.MapToFrame(0.1f, 0.1f, 0.1f, 0.1f, .9f, Points(), 640, 360, 1280, 720));
    }

    [Fact]
    public void MapToFrame_InvalidSizes_ReturnNull()
    {
        Assert.Null(FaceDetectionScaling.MapToFrame(1, 1, 10, 10, .9f, Points(), 0, 360, 1280, 720));
        Assert.Null(FaceDetectionScaling.MapToFrame(1, 1, 10, 10, .9f, Points(), 640, 360, 1280, 0));
    }

    [Fact]
    public void ClampToFrame_LegacySemantics()
    {
        Assert.Equal(new FaceRect(0, 0, 1280, 720), FaceDetectionScaling.ClampToFrame(-10, -10, 2000, 2000, 1280, 720));
        Assert.Equal(new FaceRect(1279, 719, 1, 1), FaceDetectionScaling.ClampToFrame(1279, 719, 1300, 800, 1280, 720));
        Assert.Equal(new FaceRect(5, 5, 0, 0), FaceDetectionScaling.ClampToFrame(5, 5, 3, 2, 1280, 720));
    }

    // ---- Real detector -------------------------------------------------------

    [Fact]
    public void Detector_CapZero_RunsAtNativeResolution()
    {
        using var detector = new OpenCvFaceDetector(Model);
        using var frame = Synthetic(1280, 720);

        detector.Detect(frame, 0);

        Assert.Equal(new Size(1280, 720), detector.LastDetectionInputSize);
    }

    [Theory]
    [InlineData(2688, 1520, 1280, 1280, 724)]
    [InlineData(2688, 1520, 960, 960, 543)]
    [InlineData(1280, 720, 640, 640, 360)]
    public void Detector_CapBelowFrame_DetectsOnTheFittedInput(int fw, int fh, int cap, int ew, int eh)
    {
        using var detector = new OpenCvFaceDetector(Model);
        using var frame = Synthetic(fw, fh);

        var faces = detector.Detect(frame, cap);

        Assert.Equal(new Size(ew, eh), detector.LastDetectionInputSize);
        Assert.All(faces, f =>
        {
            Assert.InRange(f.Box.X, 0, fw - 1);
            Assert.InRange(f.Box.Y, 0, fh - 1);
            Assert.InRange(f.Box.X + f.Box.Width, 1, fw);
            Assert.InRange(f.Box.Y + f.Box.Height, 1, fh);
        });
    }

    [Theory]
    [InlineData(5000)]
    [InlineData(-5)]
    [InlineData(1280)]
    [InlineData(0)]
    public void Detector_CapNotBelowFrameOrInvalid_StaysAtNativeResolution(int cap)
    {
        using var detector = new OpenCvFaceDetector(Model);
        using var frame = Synthetic(1280, 720);

        detector.Detect(frame, cap);

        Assert.Equal(new Size(1280, 720), detector.LastDetectionInputSize);
    }

    [Fact]
    public void Detector_ByteEntryPoint_IsTheFullResolutionMatPath()
    {
        using var detector = new OpenCvFaceDetector(Model);
        using var frame = Synthetic(640, 360);
        byte[] jpeg = frame.ToBytes(".jpg");

        var fromBytes = detector.Detect(jpeg);
        Assert.Equal(new Size(640, 360), detector.LastDetectionInputSize);

        var fromMat = detector.Detect(frame, 0);
        Assert.Equal(new Size(640, 360), detector.LastDetectionInputSize);

        Assert.Equal(fromBytes.Length, fromMat.Length);
    }

    [Fact]
    public void Detector_KeepsOneNativeInstancePerInputSize_NoRecreationWhenCamerasInterleave()
    {
        using var detector = new OpenCvFaceDetector(Model);
        using var small = Synthetic(640, 360);
        using var tiny = Synthetic(320, 180);

        detector.Detect(small, 0);
        detector.Detect(tiny, 0);
        int afterWarmUp = detector.DetectorInstancesCreated;

        for (int i = 0; i < 10; i++)
        {
            detector.Detect(small, 0);
            detector.Detect(tiny, 0);
        }

        Assert.Equal(afterWarmUp, detector.DetectorInstancesCreated);
        Assert.InRange(afterWarmUp, 2, 3); // two sizes (+ the 320x320 availability probe)
    }

    [Fact]
    public void Detector_CacheIsBounded_EvictsTheLeastRecentlyUsedSize()
    {
        using var detector = new OpenCvFaceDetector(Model);
        var frames = Enumerable.Range(0, OpenCvFaceDetector.MaxCachedDetectors + 2)
            .Select(i => Synthetic(320 + i * 16, 180 + i * 8)).ToArray();
        try
        {
            foreach (var f in frames) detector.Detect(f, 0);
            int afterFill = detector.DetectorInstancesCreated;

            // The most recent sizes are still cached...
            detector.Detect(frames[^1], 0);
            Assert.Equal(afterFill, detector.DetectorInstancesCreated);

            // ...the first one was evicted and has to be re-created.
            detector.Detect(frames[0], 0);
            Assert.Equal(afterFill + 1, detector.DetectorInstancesCreated);
        }
        finally
        {
            foreach (var f in frames) f.Dispose();
        }
    }

    [Fact]
    public void Detector_EmptyFrame_IsInvalidInput()
    {
        using var detector = new OpenCvFaceDetector(Model);
        using var empty = new Mat();
        Assert.Throws<InvalidFaceInputException>(() => detector.Detect(empty, 0));
    }

    // ---- helpers -------------------------------------------------------------

    private static FacePoint[] Points(params (float X, float Y)[] points)
    {
        if (points.Length == 0) points = new[] { (1f, 1f), (2f, 1f), (1.5f, 2f), (1f, 3f), (2f, 3f) };
        return points.Select(p => new FacePoint(p.X, p.Y)).ToArray();
    }

    /// <summary>Flat scene with a few shapes; contains no face.</summary>
    private static Mat Synthetic(int width, int height)
    {
        var mat = new Mat(height, width, MatType.CV_8UC3, new Scalar(90, 100, 110));
        Cv2.Rectangle(mat, new Rect(width / 8, height / 8, width / 4, height / 4), new Scalar(200, 60, 60), -1);
        Cv2.Circle(mat, new Point(width * 3 / 4, height / 2), Math.Max(4, height / 6), new Scalar(40, 180, 220), 3);
        return mat;
    }
}
