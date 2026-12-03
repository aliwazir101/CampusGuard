using OpenCvSharp;

namespace CampusGuard.Infrastructure.AI.Anpr;

public enum PlateCandidateRejectionReason
{
    None = 0,
    InvalidFrame,
    InvalidBox,
    TooSmall,
    TooWide,
    TooTall,
    ExcessiveFrameArea,
    ImplausibleAspectRatio,
    AboveConfiguredRoi,
    InvalidCornerGeometry
}

public sealed record PlateCandidateIntegrityOptions(
    bool Enabled = true,
    int MinimumWidthPixels = 40,
    int MinimumHeightPixels = 12,
    double MaximumWidthRatio = 0.45,
    double MaximumHeightRatio = 0.20,
    double MaximumFrameAreaRatio = 0.05,
    double MinimumAspectRatio = 1.50,
    double MaximumAspectRatio = 7.50,
    double MinimumCenterYRatio = 0.25,
    double CornerToleranceRatio = 0.03,
    double MinimumQuadToBoxAreaRatio = 0.20);

public sealed record PlateCandidateIntegrityDecision(
    bool Accepted,
    PlateCandidateRejectionReason Reason,
    string Detail,
    Rect Box,
    double WidthRatio,
    double HeightRatio,
    double FrameAreaRatio,
    double AspectRatio,
    double CenterYRatio,
    double QuadToBoxAreaRatio)
{
    public static PlateCandidateIntegrityDecision Accept(
        Rect box,
        double widthRatio,
        double heightRatio,
        double frameAreaRatio,
        double aspectRatio,
        double centerYRatio,
        double quadToBoxAreaRatio) =>
        new(
            true,
            PlateCandidateRejectionReason.None,
            "accepted",
            box,
            widthRatio,
            heightRatio,
            frameAreaRatio,
            aspectRatio,
            centerYRatio,
            quadToBoxAreaRatio);
}

/// <summary>
/// U20.1.2 geometry gate for LPD-YuNet candidates. The live Office-camera
/// diagnostics proved that high-confidence 700-840 x 250-290 wall/sky crops
/// were reaching OCR while the real plate was not inside the crop. This gate
/// rejects only structurally impossible or grossly oversized candidates before
/// either CRNN or PP-OCRv6 spends CPU on them. Thresholds are frame-relative so
/// the same policy works at 1080p and 4MP resolutions.
/// </summary>
public static class PlateCandidateIntegrity
{
    public static PlateCandidateIntegrityDecision Evaluate(
        int frameWidth,
        int frameHeight,
        PlateDetection detection,
        PlateCandidateIntegrityOptions? options = null)
    {
        options ??= new PlateCandidateIntegrityOptions();

        if (frameWidth <= 0 || frameHeight <= 0)
        {
            return Reject(
                PlateCandidateRejectionReason.InvalidFrame,
                "frame dimensions are invalid",
                detection.Box,
                0, 0, 0, 0, 0, 0);
        }

        Rect frameRect = new(0, 0, frameWidth, frameHeight);
        Rect box = Rect.Intersect(detection.Box, frameRect);

        if (box.Width <= 0 || box.Height <= 0)
        {
            return Reject(
                PlateCandidateRejectionReason.InvalidBox,
                "candidate does not intersect the frame",
                box,
                0, 0, 0, 0, 0, 0);
        }

        double widthRatio = (double)box.Width / frameWidth;
        double heightRatio = (double)box.Height / frameHeight;
        double frameAreaRatio = ((double)box.Width * box.Height) /
                                ((double)frameWidth * frameHeight);
        double aspectRatio = (double)box.Width / box.Height;
        double centerYRatio = (box.Y + box.Height / 2.0) / frameHeight;
        double quadToBoxAreaRatio = ComputeQuadToBoxAreaRatio(
            detection.Corners,
            box);

        if (!options.Enabled)
        {
            return PlateCandidateIntegrityDecision.Accept(
                box,
                widthRatio,
                heightRatio,
                frameAreaRatio,
                aspectRatio,
                centerYRatio,
                quadToBoxAreaRatio);
        }

        if (box.Width < options.MinimumWidthPixels ||
            box.Height < options.MinimumHeightPixels)
        {
            return Reject(
                PlateCandidateRejectionReason.TooSmall,
                $"box {box.Width}x{box.Height} is below " +
                $"{options.MinimumWidthPixels}x{options.MinimumHeightPixels}",
                box,
                widthRatio,
                heightRatio,
                frameAreaRatio,
                aspectRatio,
                centerYRatio,
                quadToBoxAreaRatio);
        }

        if (widthRatio > options.MaximumWidthRatio)
        {
            return Reject(
                PlateCandidateRejectionReason.TooWide,
                $"width ratio {widthRatio:F3} exceeds {options.MaximumWidthRatio:F3}",
                box,
                widthRatio,
                heightRatio,
                frameAreaRatio,
                aspectRatio,
                centerYRatio,
                quadToBoxAreaRatio);
        }

        if (heightRatio > options.MaximumHeightRatio)
        {
            return Reject(
                PlateCandidateRejectionReason.TooTall,
                $"height ratio {heightRatio:F3} exceeds {options.MaximumHeightRatio:F3}",
                box,
                widthRatio,
                heightRatio,
                frameAreaRatio,
                aspectRatio,
                centerYRatio,
                quadToBoxAreaRatio);
        }

        if (frameAreaRatio > options.MaximumFrameAreaRatio)
        {
            return Reject(
                PlateCandidateRejectionReason.ExcessiveFrameArea,
                $"frame-area ratio {frameAreaRatio:F3} exceeds " +
                $"{options.MaximumFrameAreaRatio:F3}",
                box,
                widthRatio,
                heightRatio,
                frameAreaRatio,
                aspectRatio,
                centerYRatio,
                quadToBoxAreaRatio);
        }

        if (aspectRatio < options.MinimumAspectRatio ||
            aspectRatio > options.MaximumAspectRatio)
        {
            return Reject(
                PlateCandidateRejectionReason.ImplausibleAspectRatio,
                $"aspect ratio {aspectRatio:F2} is outside " +
                $"{options.MinimumAspectRatio:F2}-{options.MaximumAspectRatio:F2}",
                box,
                widthRatio,
                heightRatio,
                frameAreaRatio,
                aspectRatio,
                centerYRatio,
                quadToBoxAreaRatio);
        }

        if (centerYRatio < options.MinimumCenterYRatio)
        {
            return Reject(
                PlateCandidateRejectionReason.AboveConfiguredRoi,
                $"candidate center Y {centerYRatio:F3} is above configured " +
                $"minimum {options.MinimumCenterYRatio:F3}",
                box,
                widthRatio,
                heightRatio,
                frameAreaRatio,
                aspectRatio,
                centerYRatio,
                quadToBoxAreaRatio);
        }

        if (!CornersArePlausible(
                detection.Corners,
                frameWidth,
                frameHeight,
                options.CornerToleranceRatio) ||
            quadToBoxAreaRatio < options.MinimumQuadToBoxAreaRatio)
        {
            return Reject(
                PlateCandidateRejectionReason.InvalidCornerGeometry,
                $"quad geometry is invalid or occupies only " +
                $"{quadToBoxAreaRatio:F3} of its bounding box",
                box,
                widthRatio,
                heightRatio,
                frameAreaRatio,
                aspectRatio,
                centerYRatio,
                quadToBoxAreaRatio);
        }

        return PlateCandidateIntegrityDecision.Accept(
            box,
            widthRatio,
            heightRatio,
            frameAreaRatio,
            aspectRatio,
            centerYRatio,
            quadToBoxAreaRatio);
    }

    private static PlateCandidateIntegrityDecision Reject(
        PlateCandidateRejectionReason reason,
        string detail,
        Rect box,
        double widthRatio,
        double heightRatio,
        double frameAreaRatio,
        double aspectRatio,
        double centerYRatio,
        double quadToBoxAreaRatio) =>
        new(
            false,
            reason,
            detail,
            box,
            widthRatio,
            heightRatio,
            frameAreaRatio,
            aspectRatio,
            centerYRatio,
            quadToBoxAreaRatio);

    private static bool CornersArePlausible(
        IReadOnlyList<Point2f>? corners,
        int frameWidth,
        int frameHeight,
        double toleranceRatio)
    {
        if (corners == null || corners.Count != 4)
            return false;

        double toleranceX = frameWidth * Math.Max(0, toleranceRatio);
        double toleranceY = frameHeight * Math.Max(0, toleranceRatio);

        foreach (Point2f point in corners)
        {
            if (!float.IsFinite(point.X) || !float.IsFinite(point.Y))
                return false;

            if (point.X < -toleranceX || point.X > frameWidth + toleranceX ||
                point.Y < -toleranceY || point.Y > frameHeight + toleranceY)
                return false;
        }

        return PolygonArea(corners) > 1.0;
    }

    private static double ComputeQuadToBoxAreaRatio(
        IReadOnlyList<Point2f>? corners,
        Rect box)
    {
        if (corners == null || corners.Count != 4 ||
            box.Width <= 0 || box.Height <= 0)
            return 0;

        double boxArea = (double)box.Width * box.Height;
        return Math.Clamp(PolygonArea(corners) / boxArea, 0, 2);
    }

    private static double PolygonArea(IReadOnlyList<Point2f> points)
    {
        if (points.Count < 3)
            return 0;

        double centerX = points.Average(point => point.X);
        double centerY = points.Average(point => point.Y);
        Point2f[] ordered = points
            .OrderBy(point => Math.Atan2(point.Y - centerY, point.X - centerX))
            .ToArray();

        double sum = 0;
        for (int index = 0; index < ordered.Length; index++)
        {
            Point2f current = ordered[index];
            Point2f next = ordered[(index + 1) % ordered.Length];
            sum += current.X * next.Y - next.X * current.Y;
        }

        return Math.Abs(sum) * 0.5;
    }
}
