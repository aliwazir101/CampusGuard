using OpenCvSharp;
using OpenCvSharp.Dnn;

namespace CampusGuard.Infrastructure.AI.Anpr;

public sealed record PlateDetection(Point2f[] Corners, Rect Box, float Score);

/// <summary>
/// LPD-YuNet license plate detector (OpenCV Zoo,
/// license_plate_detection_lpd_yunet_2023mar.onnx, Apache-2.0).
/// Direct port of the reference lpd_yunet.py decoder: SSD-style priors
/// over four feature-map scales, score = sqrt(cls * iou), output is the
/// plate's FOUR CORNER POINTS (a quad, not just a box) so a tilted plate
/// can be perspective-rectified before OCR. Validated in Python against
/// the zoo examples and Pakistani plate samples before this port.
/// NOT thread-safe - one instance per pipeline (same rule as YuNet face).
/// </summary>
public sealed class LpdYuNetDetector : IDisposable
{
    private static readonly int[][] MinSizes =
    {
        new[] { 10, 16, 24 },
        new[] { 32, 48 },
        new[] { 64, 96 },
        new[] { 128, 192, 256 }
    };

    private static readonly int[] Steps = { 8, 16, 32, 64 };
    private const float Variance0 = 0.1f;

    private readonly Net _net;
    private readonly float _confThreshold;
    private readonly float _nmsThreshold;
    private readonly int _keepTopK;

    private int _inputWidth = -1;
    private int _inputHeight = -1;
    private float[][] _priors = Array.Empty<float[]>();

    public LpdYuNetDetector(
        string modelPath,
        float confThreshold = 0.60f,
        float nmsThreshold = 0.30f,
        int keepTopK = 750)
    {
        if (!File.Exists(modelPath))
            throw new FileNotFoundException("LPD-YuNet model not found.", modelPath);

        _net = Net.ReadNetFromONNX(modelPath)
            ?? throw new InvalidOperationException($"Could not load LPD model: {modelPath}");
        _confThreshold = confThreshold;
        _nmsThreshold = nmsThreshold;
        _keepTopK = keepTopK;
    }

    public List<PlateDetection> Detect(
        Mat frame,
        float? confidenceThresholdOverride = null)
    {
        if (frame.Empty())
            return new List<PlateDetection>();

        if (frame.Width != _inputWidth || frame.Height != _inputHeight)
        {
            _inputWidth = frame.Width;
            _inputHeight = frame.Height;
            GeneratePriors();
        }

        // Reference: cv.dnn.blobFromImage(image) - scale 1, no mean,
        // no swap, no crop, native size. OpenCvSharp defaults differ,
        // so every argument is explicit.
        using var blob = CvDnn.BlobFromImage(
            frame, 1.0, new Size(_inputWidth, _inputHeight),
            new Scalar(0, 0, 0), swapRB: false, crop: false);

        _net.SetInput(blob);

        var outputs = new[] { new Mat(), new Mat(), new Mat() };

        try
        {
            _net.Forward(outputs, new[] { "loc", "conf", "iou" });

            outputs[0].GetArray(out float[] loc);   // [priors, 14]
            outputs[1].GetArray(out float[] conf);  // [priors, 2]
            outputs[2].GetArray(out float[] iou);   // [priors, 1]

            int count = _priors.Length;

            var corners = new float[count][];
            var scores = new float[count];
            var nmsBoxes = new List<Rect2d>(count);
            var nmsScores = new List<float>(count);

            for (int i = 0; i < count; i++)
            {
                float cls = conf[i * 2 + 1];
                float iouScore = Math.Clamp(iou[i], 0f, 1f);
                scores[i] = (float)Math.Sqrt(cls * iouScore);

                float px = _priors[i][0];
                float py = _priors[i][1];
                float pw = _priors[i][2];
                float ph = _priors[i][3];

                var quad = new float[8];
                // loc columns 4:6, 6:8, 10:12, 12:14 hold the four corners.
                // This IS the layout the model emits: verified by running the
                // real ONNX models on Pakistani plates - these columns read a
                // clean plate correctly, while a "consecutive" 4/6/8/10
                // arrangement garbles it. (Do not "tidy" this to 8/10.)
                int[] cols = { 4, 6, 10, 12 };

                for (int c = 0; c < 4; c++)
                {
                    int col = cols[c];
                    quad[c * 2] = (px + loc[i * 14 + col] * Variance0 * pw) * _inputWidth;
                    quad[c * 2 + 1] = (py + loc[i * 14 + col + 1] * Variance0 * ph) * _inputHeight;
                }

                corners[i] = quad;

                // NMS needs an axis-aligned box for its IoU test. Use the
                // bounding rectangle of the four decoded corners. (Feeding
                // raw corner POINTS as (x, y, w, h) made every box span most
                // of the frame, so heavily-overlapping duplicate detections
                // on a single plate were never suppressed.)
                float bx0 = Math.Min(Math.Min(quad[0], quad[2]), Math.Min(quad[4], quad[6]));
                float by0 = Math.Min(Math.Min(quad[1], quad[3]), Math.Min(quad[5], quad[7]));
                float bx1 = Math.Max(Math.Max(quad[0], quad[2]), Math.Max(quad[4], quad[6]));
                float by1 = Math.Max(Math.Max(quad[1], quad[3]), Math.Max(quad[5], quad[7]));
                nmsBoxes.Add(new Rect2d(bx0, by0, bx1 - bx0, by1 - by0));
                nmsScores.Add(scores[i]);
            }

            float confidenceThreshold = confidenceThresholdOverride.HasValue
                ? Math.Clamp(confidenceThresholdOverride.Value, 0.05f, 0.99f)
                : _confThreshold;

            CvDnn.NMSBoxes(
                nmsBoxes,
                nmsScores,
                confidenceThreshold,
                _nmsThreshold,
                out int[] keep);

            var results = new List<PlateDetection>();

            foreach (int idx in keep)
            {
                if (results.Count >= _keepTopK)
                    break;

                var q = corners[idx];

                var pts = new[]
                {
                    new Point2f(q[0], q[1]),
                    new Point2f(q[2], q[3]),
                    new Point2f(q[4], q[5]),
                    new Point2f(q[6], q[7])
                };

                float minX = pts.Min(p => p.X);
                float minY = pts.Min(p => p.Y);
                float maxX = pts.Max(p => p.X);
                float maxY = pts.Max(p => p.Y);

                int x = Math.Clamp((int)minX, 0, frame.Width - 1);
                int y = Math.Clamp((int)minY, 0, frame.Height - 1);
                int r = Math.Clamp((int)maxX, x + 1, frame.Width);
                int b = Math.Clamp((int)maxY, y + 1, frame.Height);

                results.Add(new PlateDetection(
                    pts, new Rect(x, y, r - x, b - y), scores[idx]));
            }

            return results;
        }
        finally
        {
            foreach (var m in outputs)
                m.Dispose();
        }
    }

    private void GeneratePriors()
    {
        int w = _inputWidth;
        int h = _inputHeight;

        // Integer halving chain exactly as the reference.
        int f2h = ((h + 1) / 2) / 2, f2w = ((w + 1) / 2) / 2;
        int f3h = f2h / 2, f3w = f2w / 2;
        int f4h = f3h / 2, f4w = f3w / 2;
        int f5h = f4h / 2, f5w = f4w / 2;
        int f6h = f5h / 2, f6w = f5w / 2;

        var featureMaps = new[]
        {
            (f3h, f3w), (f4h, f4w), (f5h, f5w), (f6h, f6w)
        };

        var priors = new List<float[]>();

        for (int k = 0; k < featureMaps.Length; k++)
        {
            var (fh, fw) = featureMaps[k];

            for (int i = 0; i < fh; i++)
            {
                for (int j = 0; j < fw; j++)
                {
                    foreach (int minSize in MinSizes[k])
                    {
                        priors.Add(new[]
                        {
                            (j + 0.5f) * Steps[k] / w,
                            (i + 0.5f) * Steps[k] / h,
                            (float)minSize / w,
                            (float)minSize / h
                        });
                    }
                }
            }
        }

        _priors = priors.ToArray();
    }

    public void Dispose() => _net.Dispose();
}
