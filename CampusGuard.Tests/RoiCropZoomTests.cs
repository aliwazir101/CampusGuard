using CampusGuard.Core.Domain.Common;
using CampusGuard.Infrastructure.Hardware;
using CampusGuard.VisionWorker.Configuration;
using CampusGuard.VisionWorker.Pipeline;
using OpenCvSharp;

namespace CampusGuard.Tests;

/// <summary>
/// PERF-1: the crop-zoom moved from "decode the fresh JPEG, crop, re-encode"
/// (CameraWorker.ApplyRoi) to a Mat transform applied before the one capture
/// encode. These tests pin the geometry to the old ApplyRoi rules, the inverse
/// mapping back to original-frame pixels, and the adapter's transform contract.
/// </summary>
public sealed class RoiCropZoomTests
{
    [Fact]
    public void Plan_MatchesLegacyApplyRoiGeometry()
    {
        var plan = RoiCropZoom.Plan(1280, 720, new RoiRegion { X = .25, Y = .25, W = .5, H = .5, Zoom = 2.0 });

        Assert.Equal(new RoiPlacement(320, 180, 640, 360, 1280, 720), plan);
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(1.001)]
    [InlineData(0)]     // legacy: zoom <= 0 means 1.0
    [InlineData(-3)]
    public void Plan_ZoomAtOrBelowOne_CropsWithoutUpscaling(double zoom)
    {
        var plan = RoiCropZoom.Plan(1280, 720, new RoiRegion { X = .1, Y = .2, W = .5, H = .5, Zoom = zoom });

        Assert.NotNull(plan);
        Assert.Equal(plan!.Value.Width, plan.Value.ZoomedWidth);
        Assert.Equal(plan.Value.Height, plan.Value.ZoomedHeight);
        Assert.Equal((128, 144, 640, 360), (plan.Value.X, plan.Value.Y, plan.Value.Width, plan.Value.Height));
    }

    [Fact]
    public void Plan_ClampsRegionInsideTheFrame()
    {
        // X=0.9 of 1280 = 1152, W=0.5 -> 640 clamps to the remaining 128 px.
        var plan = RoiCropZoom.Plan(1280, 720, new RoiRegion { X = .9, Y = 0, W = .5, H = 1.5, Zoom = 1.5 });

        Assert.Equal(new RoiPlacement(1152, 0, 128, 720, 192, 1080), plan);
    }

    [Theory]
    [InlineData(.005, 1.0)]  // 6 px wide
    [InlineData(1.0, .01)]   // 7 px high
    public void Plan_CropUnderSixteenPixels_IsRejected(double w, double h)
    {
        Assert.Null(RoiCropZoom.Plan(1280, 720, new RoiRegion { W = w, H = h, Zoom = 2 }));
    }

    [Fact]
    public void Plan_InvalidFrame_IsRejected()
    {
        Assert.Null(RoiCropZoom.Plan(0, 720, new RoiRegion()));
        Assert.Null(RoiCropZoom.Plan(1280, 0, new RoiRegion()));
    }

    [Fact]
    public void Apply_ProducesTheZoomedCropAndLeavesTheSourceUntouched()
    {
        using var frame = new Mat(720, 1280, MatType.CV_8UC3, new Scalar(10, 20, 30));
        Cv2.Rectangle(frame, new Rect(320, 180, 640, 360), new Scalar(250, 240, 230), -1);
        var before = frame.At<Vec3b>(360, 640);

        using var roi = RoiCropZoom.Apply(frame, new RoiRegion { X = .25, Y = .25, W = .5, H = .5, Zoom = 2.0 });

        Assert.NotNull(roi);
        Assert.Equal((1280, 720), (roi!.Width, roi.Height));
        Assert.Equal(before, frame.At<Vec3b>(360, 640));
        Assert.NotSame(frame, roi);
        // The bright region fills the whole ROI image.
        Assert.Equal(new Vec3b(250, 240, 230), roi.At<Vec3b>(10, 10));
        Assert.Equal(new Vec3b(250, 240, 230), roi.At<Vec3b>(700, 1270));
    }

    [Fact]
    public void Apply_NoZoom_ReturnsAnIndependentCopyOfTheCrop()
    {
        using var frame = new Mat(720, 1280, MatType.CV_8UC3, new Scalar(10, 20, 30));
        using var roi = RoiCropZoom.Apply(frame, new RoiRegion { X = .5, Y = .5, W = .5, H = .5, Zoom = 1.0 });

        Assert.NotNull(roi);
        Assert.Equal((640, 360), (roi!.Width, roi.Height));
        Assert.True(roi.IsContinuous()); // a clone, not a view into the frame
    }

    [Fact]
    public void Apply_DegenerateRegionOrEmptyFrame_ReturnsNullSoTheFullFrameIsKept()
    {
        using var frame = new Mat(720, 1280, MatType.CV_8UC3, Scalar.All(0));
        Assert.Null(RoiCropZoom.Apply(frame, new RoiRegion { W = .001, H = .001 }));
        using var empty = new Mat();
        Assert.Null(RoiCropZoom.Apply(empty, new RoiRegion()));
    }

    [Fact]
    public void MapToFrame_UndoesZoomAndAddsTheCropOffset()
    {
        var plan = RoiCropZoom.Plan(1280, 720, new RoiRegion { X = .25, Y = .25, W = .5, H = .5, Zoom = 2.0 })!.Value;

        Assert.Equal(new FaceRect(320, 180, 640, 360), RoiCropZoom.MapToFrame(new FaceRect(0, 0, 1280, 720), plan));
        Assert.Equal(new FaceRect(420, 230, 50, 25), RoiCropZoom.MapToFrame(new FaceRect(200, 100, 100, 50), plan));

        var point = RoiCropZoom.MapToFrame(new FacePoint(201f, 101f), plan);
        Assert.Equal(420.5f, point.X, 3);
        Assert.Equal(230.5f, point.Y, 3);
    }

    [Fact]
    public void MapToFrame_OddZoomUsesExactPerAxisFactors()
    {
        // 1280x720 frame, region 0.3 x 0.3 at zoom 1.7 -> crop 384x216, zoomed 653x367.
        var plan = RoiCropZoom.Plan(1280, 720, new RoiRegion { X = .1, Y = .1, W = .3, H = .3, Zoom = 1.7 })!.Value;
        Assert.Equal((653, 367), (plan.ZoomedWidth, plan.ZoomedHeight));

        var frameBox = RoiCropZoom.MapToFrame(new FaceRect(0, 0, 653, 367), plan);
        Assert.Equal(new FaceRect(128, 72, 384, 216), frameBox);
    }

    // ---- OpenCvCameraAdapter.EncodeFrame (PreEncodeTransform contract) ---------

    [Fact]
    public void EncodeFrame_WithoutTransform_EncodesTheFrame()
    {
        using var frame = new Mat(720, 1280, MatType.CV_8UC3, Scalar.All(77));
        byte[]? jpeg = OpenCvCameraAdapter.EncodeFrame(frame, null);
        Assert.Equal((1280, 720), DecodedSize(jpeg));
    }

    [Fact]
    public void EncodeFrame_TransformOutputIsEncodedThenDisposed_InputStaysAlive()
    {
        using var frame = new Mat(720, 1280, MatType.CV_8UC3, Scalar.All(77));
        Mat? produced = null;

        byte[]? jpeg = OpenCvCameraAdapter.EncodeFrame(frame, f =>
        {
            produced = RoiCropZoom.Apply(f, new RoiRegion { X = .25, Y = .25, W = .5, H = .5, Zoom = 2.0 });
            return produced;
        });

        Assert.Equal((1280, 720), DecodedSize(jpeg));
        Assert.NotNull(produced);
        Assert.True(produced!.IsDisposed);
        Assert.False(frame.IsDisposed);
    }

    [Fact]
    public void EncodeFrame_TransformReturningNullOrSameMat_PublishesTheUntouchedFrame()
    {
        using var frame = new Mat(360, 640, MatType.CV_8UC3, Scalar.All(77));

        Assert.Equal((640, 360), DecodedSize(OpenCvCameraAdapter.EncodeFrame(frame, _ => null)));
        Assert.Equal((640, 360), DecodedSize(OpenCvCameraAdapter.EncodeFrame(frame, f => f)));
        Assert.False(frame.IsDisposed);
    }

    [Fact]
    public void EncodeFrame_ThrowingTransform_NeverBlanksTheCamera()
    {
        using var frame = new Mat(360, 640, MatType.CV_8UC3, Scalar.All(77));

        byte[]? jpeg = OpenCvCameraAdapter.EncodeFrame(frame, _ => throw new InvalidOperationException("bad roi"));

        Assert.Equal((640, 360), DecodedSize(jpeg));
        Assert.False(frame.IsDisposed);
    }

    private static (int Width, int Height) DecodedSize(byte[]? jpeg)
    {
        Assert.NotNull(jpeg);
        using var decoded = Cv2.ImDecode(jpeg!, ImreadModes.Color);
        return (decoded.Width, decoded.Height);
    }
}
