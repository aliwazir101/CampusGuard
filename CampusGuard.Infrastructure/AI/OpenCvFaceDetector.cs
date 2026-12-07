using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Common;
using OpenCvSharp;

namespace CampusGuard.Infrastructure.AI;

public class OpenCvFaceDetector : IFaceDetector, IDecodedFrameFaceDetector, IDisposable
{
    private const int LandmarkStartColumn = 4;
    private const int LandmarkCount = 5;
    private const int ScoreColumn = 14;

    /// <summary>OPS-2 (D19): the default of RecognitionSettings:MinDetectionScore (see FaceDetectionThreshold).</summary>
    public const float DefaultScoreThreshold = (float)FaceDetectionThreshold.Default;
    private const float NmsThreshold = 0.3f;
    private const int TopK = 5000;

    // PERF-1: one FaceDetectorYN per input size, most recently used last.
    // Four shared consumers interleave cameras of different resolutions, so
    // a single instance was re-created (model load, ~7 ms) on every switch.
    // A handful of sizes covers every camera; the bound keeps a misbehaving
    // source from growing the list.
    public const int MaxCachedDetectors = 4;

    private readonly string _modelPath;
    private readonly List<(Size Size, FaceDetectorYN Detector)> _detectors = new();
    private bool _modelFailed;
    private readonly object _sync = new();

    public bool IsAvailable => !_modelFailed && File.Exists(_modelPath);

    /// <summary>Detector input size used by the most recent Detect call (diagnostic).</summary>
    public Size LastDetectionInputSize { get; private set; }

    /// <summary>Native detector instances created so far (diagnostic; proves the cache works).</summary>
    public int DetectorInstancesCreated { get; private set; }

    public void CheckAvailability()
    {
        lock (_sync)
        {
            if (!IsAvailable) throw new FaceModelUnavailableException();
            if (_detectors.Count > 0) return;
            try { DetectorFor(new Size(320, 320)); }
            catch { _modelFailed = true; throw new FaceModelUnavailableException(); }
        }
    }

    public static string DefaultModelPath => Path.Combine(AppContext.BaseDirectory, "AI", "yunet.onnx");

    public OpenCvFaceDetector() : this(DefaultModelPath) { }

    public OpenCvFaceDetector(string modelPath) : this(modelPath, DefaultScoreThreshold) { }

    /// <summary>
    /// OPS-2 (D19): <paramref name="scoreThreshold"/> is YuNet's own score
    /// threshold; DI passes the validated RecognitionSettings:MinDetectionScore.
    /// </summary>
    public OpenCvFaceDetector(string modelPath, float scoreThreshold)
    {
        if (!float.IsFinite(scoreThreshold) || scoreThreshold <= 0f || scoreThreshold > 1f)
            throw new ArgumentOutOfRangeException(nameof(scoreThreshold), "A score threshold is above 0 and at most 1.");
        _modelPath = modelPath;
        ScoreThreshold = scoreThreshold;
    }

    /// <summary>YuNet keeps only faces scored at or above this value.</summary>
    public float ScoreThreshold { get; }

    /// <summary>
    /// Legacy entry point: decode the JPEG and detect at full resolution.
    /// Kept for the gallery loader, enrollment screening and enrollment
    /// capture, which work on single photos.
    /// </summary>
    public CoreFaceDetection[] Detect(byte[] frameBytes)
    {
        if (!IsAvailable)
            throw new FaceModelUnavailableException();
        if (frameBytes == null || frameBytes.Length == 0)
            throw new InvalidFaceInputException();

        lock (_sync)
        {
            using var frame = Cv2.ImDecode(frameBytes, ImreadModes.Color);
            if (frame == null || frame.Empty())
                throw new InvalidFaceInputException();

            return DetectLocked(frame, 0);
        }
    }

    /// <summary>
    /// PERF-1 hot path: detect on an already-decoded frame, optionally on a
    /// downscaled copy (INTER_AREA) whose long side is capped at
    /// <paramref name="maxSidePx"/>. Results are mapped back to FRAME
    /// coordinates. The caller owns <paramref name="frame"/>; it is never
    /// modified or retained here.
    /// </summary>
    public CoreFaceDetection[] Detect(Mat frame, int maxSidePx)
    {
        if (!IsAvailable)
            throw new FaceModelUnavailableException();
        if (frame == null || frame.Empty())
            throw new InvalidFaceInputException();

        lock (_sync)
        {
            return DetectLocked(frame, maxSidePx);
        }
    }

    private CoreFaceDetection[] DetectLocked(Mat frame, int maxSidePx)
    {
        CheckAvailability();

        var (inputWidth, inputHeight) = FaceDetectionScaling.ResolveInputSize(frame.Width, frame.Height, maxSidePx);
        var inputSize = new Size(inputWidth, inputHeight);

        FaceDetectorYN detector;
        try { detector = DetectorFor(inputSize); }
        catch { _modelFailed = true; throw new FaceModelUnavailableException(); }

        Mat? resized = null;
        try
        {
            Mat input = frame;
            if (inputWidth != frame.Width || inputHeight != frame.Height)
            {
                resized = new Mat();
                Cv2.Resize(frame, resized, inputSize, 0, 0, InterpolationFlags.Area);
                input = resized;
            }

            LastDetectionInputSize = inputSize;

            using var facesMat = new Mat();
            int count = detector.Detect(input, facesMat);

            if (count <= 0 || facesMat.Empty())
                return Array.Empty<CoreFaceDetection>();

            int rows = facesMat.Rows;
            var results = new List<CoreFaceDetection>(rows);

            for (int i = 0; i < rows; i++)
            {
                var landmarks = new FacePoint[LandmarkCount];
                for (int p = 0; p < LandmarkCount; p++)
                {
                    landmarks[p] = new FacePoint(
                        facesMat.At<float>(i, LandmarkStartColumn + p * 2),
                        facesMat.At<float>(i, LandmarkStartColumn + p * 2 + 1));
                }

                var mapped = FaceDetectionScaling.MapToFrame(
                    facesMat.At<float>(i, 0),
                    facesMat.At<float>(i, 1),
                    facesMat.At<float>(i, 2),
                    facesMat.At<float>(i, 3),
                    facesMat.At<float>(i, ScoreColumn),
                    landmarks,
                    inputWidth, inputHeight, frame.Width, frame.Height);

                if (mapped != null)
                    results.Add(mapped);
            }

            return results.ToArray();
        }
        finally
        {
            resized?.Dispose();
        }
    }

    // Under _sync.
    private FaceDetectorYN DetectorFor(Size inputSize)
    {
        for (int i = 0; i < _detectors.Count; i++)
        {
            if (_detectors[i].Size.Width != inputSize.Width || _detectors[i].Size.Height != inputSize.Height)
                continue;

            var hit = _detectors[i];
            if (i != _detectors.Count - 1)
            {
                _detectors.RemoveAt(i);
                _detectors.Add(hit);
            }
            return hit.Detector;
        }

        var created = FaceDetectorYN.Create(
            model: _modelPath,
            config: "",
            inputSize: inputSize,
            scoreThreshold: ScoreThreshold,
            nmsThreshold: NmsThreshold,
            topK: TopK);
        DetectorInstancesCreated++;

        _detectors.Add((inputSize, created));
        while (_detectors.Count > MaxCachedDetectors)
        {
            _detectors[0].Detector.Dispose();
            _detectors.RemoveAt(0);
        }

        return created;
    }

    public void Dispose()
    {
        lock (_sync)
        {
            foreach (var entry in _detectors)
                entry.Detector.Dispose();
            _detectors.Clear();
        }
        GC.SuppressFinalize(this);
    }
}
