using OpenCvSharp;

namespace CampusGuard.Infrastructure.AI.Anpr;

/// <summary>
/// Camera-specific ANPR detector region. Coordinates are normalized against
/// the frame presented to the ANPR pipeline. The ROI is cropped and optionally
/// upscaled only for plate detection; face recognition, clips and evidence keep
/// the original frame.
/// </summary>
public sealed record PlateDetectionRoi(
    bool Enabled = true,
    double X = 0,
    double Y = 0,
    double Width = 1,
    double Height = 1,
    double Zoom = 1,
    float? ConfidenceThreshold = null);

/// <summary>
/// Pixel-space execution plan produced from a normalized ROI. When Applied is
/// false the detector must process the full frame. ScaleX/ScaleY map detections
/// from the detector input back into the original frame.
/// </summary>
public sealed record PlateDetectionRoiPlan(
    bool Applied,
    Rect PixelRect,
    int DetectionWidth,
    int DetectionHeight,
    double ScaleX,
    double ScaleY,
    float? ConfidenceThreshold,
    string Detail)
{
    public static PlateDetectionRoiPlan FullFrame(
        int frameWidth,
        int frameHeight,
        string detail) =>
        new(
            false,
            new Rect(0, 0, Math.Max(0, frameWidth), Math.Max(0, frameHeight)),
            Math.Max(0, frameWidth),
            Math.Max(0, frameHeight),
            1,
            1,
            null,
            detail);
}

/// <summary>
/// U20.1.4 normalized-ROI planning and coordinate mapping. Detector regressors
/// may emit corners slightly outside their cropped input. Mapped points are
/// therefore constrained to the configured full-frame ROI, preventing a crop
/// that began inside the trusted lane from reappearing on the wall or sky.
/// These functions are deliberately pure so the exact behavior is unit-tested
/// without loading OpenCV DNN models.
/// </summary>
public static class PlateDetectionRoiPlanner
{
    public static PlateDetectionRoiPlan Create(
        int frameWidth,
        int frameHeight,
        PlateDetectionRoi? roi)
    {
        if (frameWidth <= 0 || frameHeight <= 0)
            return PlateDetectionRoiPlan.FullFrame(frameWidth, frameHeight, "invalid frame");

        if (roi == null || !roi.Enabled)
            return PlateDetectionRoiPlan.FullFrame(frameWidth, frameHeight, "not configured");

        if (!double.IsFinite(roi.X) || !double.IsFinite(roi.Y) ||
            !double.IsFinite(roi.Width) || !double.IsFinite(roi.Height) ||
            !double.IsFinite(roi.Zoom) || roi.Width <= 0 || roi.Height <= 0)
        {
            return PlateDetectionRoiPlan.FullFrame(
                frameWidth,
                frameHeight,
                "invalid normalized ROI; full-frame fallback");
        }

        double left = Math.Clamp(roi.X, 0, 1);
        double top = Math.Clamp(roi.Y, 0, 1);
        double right = Math.Clamp(roi.X + roi.Width, 0, 1);
        double bottom = Math.Clamp(roi.Y + roi.Height, 0, 1);

        if (right - left < 0.02 || bottom - top < 0.02)
        {
            return PlateDetectionRoiPlan.FullFrame(
                frameWidth,
                frameHeight,
                "ROI collapses after frame clamping; full-frame fallback");
        }

        int x = Math.Clamp((int)Math.Floor(left * frameWidth), 0, frameWidth - 1);
        int y = Math.Clamp((int)Math.Floor(top * frameHeight), 0, frameHeight - 1);
        int rightPixel = Math.Clamp(
            (int)Math.Ceiling(right * frameWidth),
            x + 1,
            frameWidth);
        int bottomPixel = Math.Clamp(
            (int)Math.Ceiling(bottom * frameHeight),
            y + 1,
            frameHeight);

        var pixelRect = new Rect(x, y, rightPixel - x, bottomPixel - y);
        double zoom = Math.Clamp(roi.Zoom, 1.0, 4.0);
        int detectionWidth = Math.Max(1, (int)Math.Round(pixelRect.Width * zoom));
        int detectionHeight = Math.Max(1, (int)Math.Round(pixelRect.Height * zoom));
        double scaleX = (double)detectionWidth / pixelRect.Width;
        double scaleY = (double)detectionHeight / pixelRect.Height;

        float? threshold = roi.ConfidenceThreshold.HasValue
            ? Math.Clamp(roi.ConfidenceThreshold.Value, 0.05f, 0.99f)
            : null;

        return new PlateDetectionRoiPlan(
            true,
            pixelRect,
            detectionWidth,
            detectionHeight,
            scaleX,
            scaleY,
            threshold,
            "configured ANPR ROI");
    }

    public static PlateDetection MapToFullFrame(
        PlateDetection detection,
        PlateDetectionRoiPlan plan,
        int frameWidth,
        int frameHeight)
    {
        if (!plan.Applied)
            return detection;

        if (detection.Corners.Length == 0 ||
            plan.PixelRect.Width <= 0 || plan.PixelRect.Height <= 0)
            return detection;

        float roiLeft = plan.PixelRect.X;
        float roiTop = plan.PixelRect.Y;
        float roiRight = plan.PixelRect.Right;
        float roiBottom = plan.PixelRect.Bottom;

        Point2f[] corners = detection.Corners
            .Select(point => new Point2f(
                Math.Clamp(
                    (float)(plan.PixelRect.X + point.X / plan.ScaleX),
                    roiLeft,
                    roiRight),
                Math.Clamp(
                    (float)(plan.PixelRect.Y + point.Y / plan.ScaleY),
                    roiTop,
                    roiBottom)))
            .ToArray();

        float minX = corners.Min(point => point.X);
        float minY = corners.Min(point => point.Y);
        float maxX = corners.Max(point => point.X);
        float maxY = corners.Max(point => point.Y);

        int roiLastX = Math.Min(frameWidth - 1, plan.PixelRect.Right - 1);
        int roiLastY = Math.Min(frameHeight - 1, plan.PixelRect.Bottom - 1);
        int roiRightExclusive = Math.Min(frameWidth, plan.PixelRect.Right);
        int roiBottomExclusive = Math.Min(frameHeight, plan.PixelRect.Bottom);

        int x = Math.Clamp(
            (int)Math.Floor(minX),
            Math.Max(0, plan.PixelRect.X),
            Math.Max(0, roiLastX));
        int y = Math.Clamp(
            (int)Math.Floor(minY),
            Math.Max(0, plan.PixelRect.Y),
            Math.Max(0, roiLastY));
        int right = Math.Clamp(
            (int)Math.Ceiling(maxX),
            x + 1,
            Math.Max(x + 1, roiRightExclusive));
        int bottom = Math.Clamp(
            (int)Math.Ceiling(maxY),
            y + 1,
            Math.Max(y + 1, roiBottomExclusive));

        return new PlateDetection(
            corners,
            new Rect(x, y, right - x, bottom - y),
            detection.Score);
    }

    public static bool IsInsideMappedRoi(
        PlateDetection detection,
        PlateDetectionRoiPlan plan,
        double tolerancePixels = 0.5)
    {
        if (!plan.Applied)
            return true;

        double tolerance = Math.Max(0, tolerancePixels);
        double left = plan.PixelRect.X - tolerance;
        double top = plan.PixelRect.Y - tolerance;
        double right = plan.PixelRect.Right + tolerance;
        double bottom = plan.PixelRect.Bottom + tolerance;

        if (detection.Box.X < left || detection.Box.Y < top ||
            detection.Box.Right > right || detection.Box.Bottom > bottom)
            return false;

        return detection.Corners.All(point =>
            float.IsFinite(point.X) && float.IsFinite(point.Y) &&
            point.X >= left && point.X <= right &&
            point.Y >= top && point.Y <= bottom);
    }
}
