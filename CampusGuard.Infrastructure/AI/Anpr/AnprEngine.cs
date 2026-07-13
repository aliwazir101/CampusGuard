using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace CampusGuard.Infrastructure.AI.Anpr;

public sealed record PlateResult(
    Rect Box,
    float Score,
    string DirectText,
    IReadOnlyList<string> Lines)
{
    /// <summary>Best normalized text: joined lines when the splitter found
    /// any, otherwise the direct quad read. A-Z0-9 only.</summary>
    public string Text => Lines.Count > 0 ? string.Concat(Lines) : DirectText;
}

/// <summary>
/// Automatic Number Plate Recognition engine: LPD-YuNet detection
/// (4-corner quads) -> corner ordering -> two OCR paths per plate:
/// a direct perspective-rectified read of the quad, and a line-split
/// read of the bounding-box crop (for two-line Pakistani plates).
/// One instance per pipeline (the underlying nets are not thread-safe).
/// </summary>
public sealed class AnprEngine : IDisposable
{
    private readonly LpdYuNetDetector _detector;
    private readonly CrnnPlateReader _reader;
    private readonly PlateLineSplitter _splitter;
    private readonly ILogger? _logger;

    public AnprEngine(
        string lpdModelPath, string crnnModelPath,
        float confThreshold = 0.60f, ILogger? logger = null)
    {
        _logger = logger;
        _detector = new LpdYuNetDetector(lpdModelPath, confThreshold);
        _reader = new CrnnPlateReader(crnnModelPath, logger);
        _splitter = new PlateLineSplitter(_reader);
    }

    public List<PlateResult> Analyze(Mat frame)
    {
        var results = new List<PlateResult>();

        foreach (var detection in _detector.Detect(frame))
        {
            var ordered = OrderBlTlTrBr(detection.Corners);

            string direct = "";
            var lines = new List<string>();

            try
            {
                direct = _reader.Read(frame, ordered);
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Direct plate read failed (degenerate quad?).");
            }

            try
            {
                using var crop = new Mat(frame, detection.Box);
                lines = _splitter.ReadLines(crop);
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Line-split read failed (box clamped to nothing?).");
            }

            results.Add(new PlateResult(detection.Box, detection.Score, direct, lines));
        }

        return results;
    }

    /// <summary>Orders 4 arbitrary corners as bottom-left, top-left,
    /// top-right, bottom-right (the CRNN target order) using the classic
    /// coordinate sum/difference trick.</summary>
    private static Point2f[] OrderBlTlTrBr(Point2f[] pts)
    {
        Point2f tl = pts[0], br = pts[0], tr = pts[0], bl = pts[0];
        float minSum = float.MaxValue, maxSum = float.MinValue;
        float minDiff = float.MaxValue, maxDiff = float.MinValue;

        foreach (var p in pts)
        {
            float sum = p.X + p.Y;
            float diff = p.Y - p.X;

            if (sum < minSum) { minSum = sum; tl = p; }
            if (sum > maxSum) { maxSum = sum; br = p; }
            if (diff < minDiff) { minDiff = diff; tr = p; }
            if (diff > maxDiff) { maxDiff = diff; bl = p; }
        }

        return new[] { bl, tl, tr, br };
    }

    public void Dispose()
    {
        _detector.Dispose();
        _reader.Dispose();
    }
}
