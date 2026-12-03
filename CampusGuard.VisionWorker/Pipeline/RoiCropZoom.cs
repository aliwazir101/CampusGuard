using CampusGuard.Core.Domain.Common;
using CampusGuard.VisionWorker.Configuration;
using OpenCvSharp;

namespace CampusGuard.VisionWorker.Pipeline;

/// <summary>
/// Placement of one camera's crop-zoom region inside its frame, in whole
/// pixels: the crop rectangle and the size of the zoomed image that downstream
/// stages treat as "the frame". Produced by <see cref="RoiCropZoom.Plan"/>.
/// </summary>
public readonly record struct RoiPlacement(
    int X, int Y, int Width, int Height, int ZoomedWidth, int ZoomedHeight)
{
    public double ScaleX => Width / (double)ZoomedWidth;
    public double ScaleY => Height / (double)ZoomedHeight;
}

/// <summary>
/// PERF-1: the digital crop-zoom (RecognitionSettings.CameraRoi) as a pure
/// plan plus a Mat transform. Before PERF-1 the worker decoded the freshly
/// encoded capture JPEG, cropped, zoomed and re-encoded it on every frame
/// (ApplyRoi). The same geometry now runs on the captured Mat BEFORE the one
/// JPEG encode (OpenCvCameraAdapter.PreEncodeTransform), so the ROI image
/// stays the working frame for every downstream stage (face, plate, clips)
/// exactly as before, minus one decode and one encode per frame.
///
/// Semantics preserved from ApplyRoi: fractions clamped to 0..1, rounded to
/// pixels, clamped inside the frame, crops under 16 px in either dimension
/// are rejected (full frame kept), zoom at or below 1.001 means crop only,
/// larger zoom upscales with INTER_CUBIC.
/// </summary>
public static class RoiCropZoom
{
    public const int MinimumCropPx = 16;

    /// <summary>Pixel placement for a frame size and region; null when the region is degenerate.</summary>
    public static RoiPlacement? Plan(int frameWidth, int frameHeight, RoiRegion roi)
    {
        if (frameWidth <= 0 || frameHeight <= 0 || roi == null)
            return null;

        int x = (int)Math.Round(Math.Clamp(roi.X, 0.0, 1.0) * frameWidth);
        int y = (int)Math.Round(Math.Clamp(roi.Y, 0.0, 1.0) * frameHeight);
        int w = (int)Math.Round(Math.Clamp(roi.W, 0.0, 1.0) * frameWidth);
        int h = (int)Math.Round(Math.Clamp(roi.H, 0.0, 1.0) * frameHeight);

        x = Math.Clamp(x, 0, Math.Max(0, frameWidth - 1));
        y = Math.Clamp(y, 0, Math.Max(0, frameHeight - 1));
        w = Math.Clamp(w, 1, frameWidth - x);
        h = Math.Clamp(h, 1, frameHeight - y);
        if (w < MinimumCropPx || h < MinimumCropPx)
            return null;

        double z = roi.Zoom <= 0 ? 1.0 : roi.Zoom;
        int zw = w, zh = h;
        if (z > 1.001)
        {
            zw = (int)Math.Round(w * z);
            zh = (int)Math.Round(h * z);
        }

        return new RoiPlacement(x, y, w, h, Math.Max(1, zw), Math.Max(1, zh));
    }

    /// <summary>
    /// Crop (and zoom) a captured frame per <paramref name="roi"/>. Returns a
    /// NEW Mat the caller owns, or null when the region is degenerate so the
    /// caller keeps the full frame. The input is never modified.
    /// </summary>
    public static Mat? Apply(Mat frame, RoiRegion roi)
    {
        if (frame == null || frame.Empty())
            return null;

        var plan = Plan(frame.Width, frame.Height, roi);
        if (plan is not { } p)
            return null;

        using var crop = new Mat(frame, new Rect(p.X, p.Y, p.Width, p.Height));
        if (p.ZoomedWidth == p.Width && p.ZoomedHeight == p.Height)
            return crop.Clone();

        var zoomed = new Mat();
        Cv2.Resize(crop, zoomed, new Size(p.ZoomedWidth, p.ZoomedHeight), 0, 0, InterpolationFlags.Cubic);
        return zoomed;
    }

    /// <summary>
    /// Compose a box expressed in ROI-image pixels back to ORIGINAL-frame
    /// pixels (undo zoom, add the crop offset). Downstream stages keep working
    /// in ROI-image coordinates, as before; this is for evidence/diagnostics
    /// that need the original frame position.
    /// </summary>
    public static FaceRect MapToFrame(FaceRect roiImageBox, RoiPlacement placement)
    {
        int left = placement.X + RoundToInt(roiImageBox.X * placement.ScaleX);
        int top = placement.Y + RoundToInt(roiImageBox.Y * placement.ScaleY);
        int right = placement.X + RoundToInt((roiImageBox.X + roiImageBox.Width) * placement.ScaleX);
        int bottom = placement.Y + RoundToInt((roiImageBox.Y + roiImageBox.Height) * placement.ScaleY);
        return new FaceRect(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));
    }

    public static FacePoint MapToFrame(FacePoint roiImagePoint, RoiPlacement placement) => new(
        (float)(placement.X + roiImagePoint.X * placement.ScaleX),
        (float)(placement.Y + roiImagePoint.Y * placement.ScaleY));

    private static int RoundToInt(double value) =>
        (int)Math.Round(value, MidpointRounding.AwayFromZero);
}
