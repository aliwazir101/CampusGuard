using CampusGuard.Infrastructure.AI.Anpr;
using OpenCvSharp;

namespace CampusGuard.VisionWorker.Diagnostics;

public sealed record AnprShadowCropQuality(
    int Width,
    int Height,
    double MeanBrightness,
    double Sharpness);

/// <summary>
/// Non-operational image diagnostics for a detector crop. Brightness is the
/// grayscale mean (0..255); sharpness is Laplacian variance. These values are
/// evidence for camera/framing tuning only and never gate an ANPR event.
/// </summary>
public static class AnprShadowCropDiagnostics
{
    public static AnprShadowCropQuality Measure(Mat frame, PlateResult plate)
    {
        Rect box = Clamp(plate.Box, frame.Width, frame.Height);
        if (frame.Empty() || box.Width <= 0 || box.Height <= 0)
            return new AnprShadowCropQuality(0, 0, 0, 0);

        using var crop = new Mat(frame, box);
        using var gray = new Mat();
        using var laplacian = new Mat();

        if (crop.Channels() == 1)
            crop.CopyTo(gray);
        else
            Cv2.CvtColor(crop, gray, ColorConversionCodes.BGR2GRAY);

        double brightness = Cv2.Mean(gray).Val0;
        Cv2.Laplacian(gray, laplacian, MatType.CV_64F);
        Cv2.MeanStdDev(laplacian, out _, out Scalar stddev);
        double sharpness = stddev.Val0 * stddev.Val0;

        return new AnprShadowCropQuality(
            box.Width,
            box.Height,
            Math.Round(brightness, 1),
            Math.Round(sharpness, 1));
    }

    public static Rect Clamp(Rect box, int frameWidth, int frameHeight)
    {
        if (frameWidth <= 0 || frameHeight <= 0)
            return new Rect();

        int x = Math.Clamp(box.X, 0, frameWidth);
        int y = Math.Clamp(box.Y, 0, frameHeight);
        int right = Math.Clamp(box.Right, 0, frameWidth);
        int bottom = Math.Clamp(box.Bottom, 0, frameHeight);

        return right <= x || bottom <= y
            ? new Rect()
            : new Rect(x, y, right - x, bottom - y);
    }
}
