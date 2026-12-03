using CampusGuard.Core.Domain.Common;

namespace CampusGuard.Infrastructure.AI;

/// <summary>
/// PERF-1: pure geometry for running face detection on a downscaled copy of
/// the frame and mapping the results back to full-frame pixels. No OpenCV
/// types, no state - unit-tested in isolation.
/// </summary>
public static class FaceDetectionScaling
{
    /// <summary>
    /// Detector input size for a frame and a long-side cap. 0 (or any
    /// non-positive value) and any cap at or above the frame's long side
    /// return the frame size unchanged: the detector then runs at native
    /// resolution exactly as before. Otherwise the frame is fitted to the
    /// cap preserving aspect ratio (rounded to whole pixels, never below 1).
    /// </summary>
    public static (int Width, int Height) ResolveInputSize(int frameWidth, int frameHeight, int maxSidePx)
    {
        int longSide = Math.Max(frameWidth, frameHeight);
        if (maxSidePx <= 0 || longSide <= 0 || maxSidePx >= longSide)
            return (frameWidth, frameHeight);

        double scale = maxSidePx / (double)longSide;
        return (
            Math.Max(1, (int)Math.Round(frameWidth * scale, MidpointRounding.AwayFromZero)),
            Math.Max(1, (int)Math.Round(frameHeight * scale, MidpointRounding.AwayFromZero)));
    }

    /// <summary>
    /// Map one raw detector row (box as floats in INPUT pixels, five
    /// landmarks) to FRAME pixels and clamp it to the frame. Returns null
    /// when the clamped box is empty (the legacy path skipped those too).
    ///
    /// When the input IS the frame (no downscale) the legacy integer
    /// arithmetic is reproduced bit-for-bit: truncate x/y/w/h, then clamp.
    /// When the input is smaller, the box corners are scaled by the exact
    /// per-axis factors and rounded to the nearest pixel; landmarks are
    /// scaled as floats without rounding.
    /// </summary>
    public static CoreFaceDetection? MapToFrame(
        float x, float y, float width, float height, float score, FacePoint[] landmarks,
        int inputWidth, int inputHeight, int frameWidth, int frameHeight)
    {
        if (inputWidth <= 0 || inputHeight <= 0 || frameWidth <= 0 || frameHeight <= 0)
            return null;

        FaceRect box;
        FacePoint[] mapped;

        if (inputWidth == frameWidth && inputHeight == frameHeight)
        {
            // Legacy path (OpenCvFaceDetector before PERF-1): (int) casts, then clamp.
            int ix = (int)x, iy = (int)y, iw = (int)width, ih = (int)height;
            box = ClampToFrame(ix, iy, ix + iw, iy + ih, frameWidth, frameHeight);
            mapped = landmarks;
        }
        else
        {
            double sx = frameWidth / (double)inputWidth;
            double sy = frameHeight / (double)inputHeight;

            int left = RoundToInt(x * sx);
            int top = RoundToInt(y * sy);
            int right = RoundToInt((x + width) * sx);
            int bottom = RoundToInt((y + height) * sy);
            box = ClampToFrame(left, top, right, bottom, frameWidth, frameHeight);

            mapped = new FacePoint[landmarks.Length];
            for (int i = 0; i < landmarks.Length; i++)
                mapped[i] = new FacePoint((float)(landmarks[i].X * sx), (float)(landmarks[i].Y * sy));
        }

        if (box.Width <= 0 || box.Height <= 0)
            return null;

        return new CoreFaceDetection { Box = box, Score = score, Landmarks = mapped };
    }

    /// <summary>
    /// Legacy clamp (identical to the pre-PERF-1 detector): x/y into
    /// [0, size-1], right/bottom into [0, size], width/height never negative.
    /// </summary>
    public static FaceRect ClampToFrame(int left, int top, int right, int bottom, int frameWidth, int frameHeight)
    {
        int x = Math.Clamp(left, 0, Math.Max(0, frameWidth - 1));
        int y = Math.Clamp(top, 0, Math.Max(0, frameHeight - 1));
        int r = Math.Clamp(right, 0, frameWidth);
        int b = Math.Clamp(bottom, 0, frameHeight);
        return new FaceRect(x, y, Math.Max(r - x, 0), Math.Max(b - y, 0));
    }

    private static int RoundToInt(double value) =>
        (int)Math.Round(value, MidpointRounding.AwayFromZero);
}
