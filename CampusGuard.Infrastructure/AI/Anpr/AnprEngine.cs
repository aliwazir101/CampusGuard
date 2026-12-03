using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace CampusGuard.Infrastructure.AI.Anpr;

public sealed record PlateResult(
    Rect Box,
    float Score,
    string DirectText,
    IReadOnlyList<string> Lines,
    // R1: OCR sequence confidences for both paths (0 when unavailable).
    double DirectConfidence = 0,
    IReadOnlyList<double>? LineConfidences = null,
    IReadOnlyList<Point2f>? Corners = null)
{
    /// <summary>R1: confidence + format-aware choice between the direct
    /// quad read and the line-split read (previously the line-split path
    /// always won when non-empty).</summary>
    public PlateTextArbiter.Choice Chosen =>
        PlateTextArbiter.Choose(DirectText, DirectConfidence, Lines, LineConfidences);

    /// <summary>Best normalized text (A-Z0-9 only).</summary>
    public string Text => Chosen.Text;

    /// <summary>Sequence confidence of the chosen read (0..1).</summary>
    public double ReadConfidence => Chosen.Confidence;
}

public sealed record PlateCandidateDiagnostic(
    Rect Box,
    float Score,
    PlateCandidateIntegrityDecision Integrity);

public sealed record AnprFrameAnalysis(
    List<PlateResult> Plates,
    IReadOnlyList<PlateCandidateDiagnostic> RejectedCandidates,
    int TotalDetections,
    PlateDetectionRoiPlan DetectionRoi);

/// <summary>
/// Automatic Number Plate Recognition engine: LPD-YuNet detection
/// (4-corner quads) -> corner ordering -> two OCR paths per plate:
/// a direct perspective-rectified read of the quad, and a line-split
/// read of the bounding-box crop (for two-line Pakistani plates). R1:
/// detection boxes are clamped to the frame before cropping, both paths
/// carry OCR confidence, and the winning text is chosen by confidence
/// plus a Pakistani plate-format bonus (PlateTextArbiter).
/// One instance per pipeline (the underlying nets are not thread-safe).
/// </summary>
public sealed class AnprEngine : IAnprEngine
{
    private readonly LpdYuNetDetector _detector;
    private readonly CrnnPlateReader _reader;
    private readonly PlateLineSplitter _splitter;
    private readonly IPlateShadowReader _shadowReader;
    private readonly PlateCandidateIntegrityOptions _candidateIntegrity;
    private readonly ILogger? _logger;

    public AnprEngine(
        string lpdModelPath, string crnnModelPath,
        float confThreshold = 0.60f, ILogger? logger = null,
        IPlateShadowReader? shadowReader = null,
        PlateCandidateIntegrityOptions? candidateIntegrity = null)
    {
        _logger = logger;
        _detector = new LpdYuNetDetector(lpdModelPath, confThreshold);
        _reader = new CrnnPlateReader(crnnModelPath, logger);
        _splitter = new PlateLineSplitter(_reader);
        _shadowReader = shadowReader ?? new DisabledPlateShadowReader(
            PlateShadowReadStatus.Disabled,
            "PP-OCRv6 shadow",
            "Shadow reader was not registered.");
        _candidateIntegrity = candidateIntegrity ?? new PlateCandidateIntegrityOptions();
    }

    public List<PlateResult> Analyze(Mat frame) =>
        AnalyzeDetailed(frame).Plates;

    public AnprFrameAnalysis AnalyzeDetailed(
        Mat frame,
        PlateDetectionRoi? detectionRoi = null)
    {
        var results = new List<PlateResult>();
        var rejected = new List<PlateCandidateDiagnostic>();
        var frameRect = new Rect(0, 0, frame.Cols, frame.Rows);
        PlateDetectionRoiPlan roiPlan = PlateDetectionRoiPlanner.Create(
            frame.Width,
            frame.Height,
            detectionRoi);
        List<PlateDetection> detections = DetectCandidates(frame, roiPlan);

        foreach (PlateDetection detection in detections)
        {
            PlateCandidateIntegrityDecision integrity =
                PlateCandidateIntegrity.Evaluate(
                    frame.Width,
                    frame.Height,
                    detection,
                    _candidateIntegrity);

            if (!integrity.Accepted)
            {
                rejected.Add(new PlateCandidateDiagnostic(
                    integrity.Box,
                    detection.Score,
                    integrity));
                continue;
            }

            // R1: clamp before cropping - a box poking past the frame edge
            // used to throw (caught) and lose the read entirely.
            var box = Rect.Intersect(integrity.Box, frameRect);

            if (box.Width < 8 || box.Height < 8)
                continue;

            var ordered = OrderBlTlTrBr(detection.Corners);

            string direct = "";
            double directConf = 0;
            var lines = new List<string>();
            var lineConfs = new List<double>();

            try
            {
                (direct, directConf) = _reader.ReadWithConfidence(frame, ordered);
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Direct plate read failed (degenerate quad?).");
            }

            try
            {
                using var crop = new Mat(frame, box);

                foreach (var (text, confidence) in _splitter.ReadLinesWithConfidence(crop))
                {
                    lines.Add(text);
                    lineConfs.Add(confidence);
                }
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Line-split read failed.");
            }

            results.Add(new PlateResult(
                box, detection.Score, direct, lines, directConf, lineConfs, ordered));
        }

        return new AnprFrameAnalysis(
            results,
            rejected,
            detections.Count,
            roiPlan);
    }

    private List<PlateDetection> DetectCandidates(
        Mat frame,
        PlateDetectionRoiPlan roiPlan)
    {
        if (!roiPlan.Applied)
            return _detector.Detect(frame);

        using var crop = new Mat(frame, roiPlan.PixelRect);
        Mat detectorInput = crop;
        Mat? resized = null;

        try
        {
            if (roiPlan.DetectionWidth != crop.Width ||
                roiPlan.DetectionHeight != crop.Height)
            {
                resized = new Mat();
                Cv2.Resize(
                    crop,
                    resized,
                    new Size(roiPlan.DetectionWidth, roiPlan.DetectionHeight),
                    0,
                    0,
                    InterpolationFlags.Cubic);
                detectorInput = resized;
            }

            return _detector
                .Detect(detectorInput, roiPlan.ConfidenceThreshold)
                .Select(detection => PlateDetectionRoiPlanner.MapToFullFrame(
                    detection,
                    roiPlan,
                    frame.Width,
                    frame.Height))
                .ToList();
        }
        finally
        {
            resized?.Dispose();
        }
    }


    /// <summary>
    /// U20 shadow recognition. This result is diagnostic only and never
    /// changes the production CRNN/consensus/canonical-track decision.
    /// </summary>
    public PlateShadowRead ReadShadow(Mat frame, PlateResult plate) =>
        _shadowReader.Read(frame, plate.Corners, plate.Box);

    public bool IsShadowAvailable => _shadowReader.IsAvailable;
    public string ShadowModelName => _shadowReader.ModelName;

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
