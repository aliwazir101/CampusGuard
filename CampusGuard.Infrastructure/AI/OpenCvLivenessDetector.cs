using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Common;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
using OpenCvSharp.Dnn;

namespace CampusGuard.Infrastructure.AI;

/// <summary>
/// Passive liveness / presentation-attack detection (PAD) on the plain
/// camera stream - no user cooperation, no extra hardware. Runs the two
/// official MiniFASNet models (Silent-Face-Anti-Spoofing, Minivision,
/// Apache-2.0; converted to ONNX from the released weights and verified
/// numerically against the PyTorch originals):
///
///   AI\minifasnet_v2_scale2_7_80x80.onnx    (crop scale 2.7)
///   AI\minifasnet_v1se_scale4_0_80x80.onnx  (crop scale 4.0)
///
/// Each model sees a SCALE-EXPANDED crop around the face box (the models
/// were trained to read recapture context - screen bezels, print edges,
/// moire - around the face, so feeding a tight face crop breaks them).
/// Softmax outputs of both models are summed; class 1 is "genuine". The
/// returned score is the averaged genuine probability, and the caller
/// applies RecognitionSettings.LivenessThreshold on top.
///
/// Preprocessing is deliberately unusual and must not be "fixed": the
/// original training pipeline's ToTensor has div(255) COMMENTED OUT, so
/// the network expects RAW 0-255 float BGR input. BlobFromImage with
/// scaleFactor 1.0 and no mean subtraction reproduces it exactly
/// (validated: cv2.dnn logits match PyTorch to ~3e-06 and the repo's
/// labeled real/spoof samples classify correctly).
///
/// FAIL-SAFE BY DESIGN: liveness is an enhancement, never a dependency.
/// Missing/corrupt model files log ONE error and leave IsAvailable
/// false - the recognition pipeline keeps running and every event is
/// recorded honestly as "not checked" (Verified=false, Score=null).
/// This class never throws into the camera pipeline.
///
/// Cost: ~15-25 ms CPU per call (one frame decode + two 80x80
/// forwards). Callers invoke it per stabilizer-approved EVENT, not per
/// frame, so the load is negligible next to detection/embedding.
/// </summary>
public class OpenCvLivenessDetector : ILivenessDetector, IDecodedFrameLivenessDetector, IDisposable
{
    private const int InputSize = 80;
    private const double ScaleV2 = 2.7;
    private const double ScaleV1Se = 4.0;

    private readonly ILogger<OpenCvLivenessDetector> _logger;
    private readonly object _sync = new();

    private readonly Net? _netV2;
    private readonly Net? _netV1Se;

    public bool IsAvailable { get; }

    public OpenCvLivenessDetector(ILogger<OpenCvLivenessDetector> logger)
    {
        _logger = logger;

        string pathV2 = Path.Combine(
            AppContext.BaseDirectory, "AI", "minifasnet_v2_scale2_7_80x80.onnx");
        string pathV1Se = Path.Combine(
            AppContext.BaseDirectory, "AI", "minifasnet_v1se_scale4_0_80x80.onnx");

        try
        {
            if (!File.Exists(pathV2) || !File.Exists(pathV1Se))
            {
                _logger.LogError(
                    "Liveness models not found ('{PathV2}', '{PathV1Se}') - " +
                    "anti-spoofing is DISABLED. Events will record liveness " +
                    "as not-checked; recognition continues normally.",
                    pathV2, pathV1Se);
                return;
            }

            _netV2 = CvDnn.ReadNetFromOnnx(pathV2);
            _netV1Se = CvDnn.ReadNetFromOnnx(pathV1Se);

            if (_netV2 == null || _netV1Se == null)
            {
                _logger.LogError(
                    "Liveness models failed to load - anti-spoofing is DISABLED. " +
                    "Events will record liveness as not-checked.");
                return;
            }

            IsAvailable = true;
            _logger.LogInformation(
                "Liveness detector ready (MiniFASNetV2 + V1SE, 80x80, CPU).");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "Liveness model initialization failed - anti-spoofing is " +
                "DISABLED. Events will record liveness as not-checked.");
            _netV2?.Dispose();
            _netV1Se?.Dispose();
            _netV2 = null;
            _netV1Se = null;
        }
    }

    public Task<LivenessResult> VerifyLivenessAsync(byte[] imageBytes, CoreFaceDetection detection)
    {
        if (!IsAvailable || imageBytes == null || imageBytes.Length == 0 ||
            detection == null || detection.Box.Width <= 0 || detection.Box.Height <= 0)
        {
            return Task.FromResult(new LivenessResult(false, 0f));
        }

        try
        {
            // One net pair serves every camera consumer; DNN Nets are not
            // thread-safe, and events are rare enough that a plain lock
            // costs nothing.
            lock (_sync)
            {
                using var frame = Cv2.ImDecode(imageBytes, ImreadModes.Color);
                if (frame == null || frame.Empty())
                    return Task.FromResult(new LivenessResult(false, 0f));

                return Task.FromResult(VerifyLocked(frame, detection.Box));
            }
        }
        catch (Exception ex)
        {
            // Never let a PAD hiccup near the pipeline: report "not
            // checked" and keep going.
            _logger.LogWarning(ex, "Liveness check failed - treating event as not-checked.");
            return Task.FromResult(new LivenessResult(false, 0f));
        }
    }

    /// <summary>
    /// PERF-1: same verdict from an already-decoded frame (no JPEG decode).
    /// The caller owns <paramref name="frame"/>; it is read inside this call
    /// only, never modified or retained.
    /// </summary>
    public Task<LivenessResult> VerifyLivenessAsync(Mat frame, CoreFaceDetection detection)
    {
        if (!IsAvailable || frame == null || frame.Empty() ||
            detection == null || detection.Box.Width <= 0 || detection.Box.Height <= 0)
        {
            return Task.FromResult(new LivenessResult(false, 0f));
        }

        try
        {
            lock (_sync)
            {
                return Task.FromResult(VerifyLocked(frame, detection.Box));
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Liveness check failed - treating event as not-checked.");
            return Task.FromResult(new LivenessResult(false, 0f));
        }
    }

    // Under _sync.
    private LivenessResult VerifyLocked(Mat frame, FaceRect box)
    {
        double p0 = 0, p1 = 0, p2 = 0;

        Accumulate(_netV2!, frame, box, ScaleV2, ref p0, ref p1, ref p2);
        Accumulate(_netV1Se!, frame, box, ScaleV1Se, ref p0, ref p1, ref p2);

        // Original fusion: argmax over the SUM of both softmaxes;
        // class 1 is genuine. Score = averaged genuine probability.
        bool isLive = p1 >= p0 && p1 >= p2;
        float score = (float)(p1 / 2.0);

        return new LivenessResult(isLive, score);
    }

    private static void Accumulate(
        Net net, Mat frame, FaceRect box, double scale,
        ref double p0, ref double p1, ref double p2)
    {
        using var crop = CropScaled(frame, box, scale);
        using var blob = CvDnn.BlobFromImage(
            crop,
            scaleFactor: 1.0,                       // RAW 0-255 - see class docs.
            size: new Size(InputSize, InputSize),
            mean: default,
            swapRB: false,                          // Models are BGR-trained.
            crop: false);

        net.SetInput(blob);
        using var logits = net.Forward();

        var (s0, s1, s2) = Softmax(
            logits.At<float>(0, 0),
            logits.At<float>(0, 1),
            logits.At<float>(0, 2));

        p0 += s0;
        p1 += s1;
        p2 += s2;
    }

    /// <summary>
    /// Exact port of the official CropImage._get_new_box: expand the face
    /// box by SCALE around its center, shift (not shrink) back inside the
    /// frame when it overflows, then resize the crop to 80x80. Truncation
    /// to int matches the Python int() on the non-negative results.
    /// </summary>
    private static Mat CropScaled(Mat frame, FaceRect box, double scale)
    {
        int srcW = frame.Width;
        int srcH = frame.Height;

        double effScale = Math.Min((srcH - 1) / (double)box.Height,
                          Math.Min((srcW - 1) / (double)box.Width, scale));

        double newW = box.Width * effScale;
        double newH = box.Height * effScale;
        double cx = box.Width / 2.0 + box.X;
        double cy = box.Height / 2.0 + box.Y;

        double ltx = cx - newW / 2.0;
        double lty = cy - newH / 2.0;
        double rbx = cx + newW / 2.0;
        double rby = cy + newH / 2.0;

        if (ltx < 0) { rbx -= ltx; ltx = 0; }
        if (lty < 0) { rby -= lty; lty = 0; }
        if (rbx > srcW - 1) { ltx -= rbx - srcW + 1; rbx = srcW - 1; }
        if (rby > srcH - 1) { lty -= rby - srcH + 1; rby = srcH - 1; }

        int x1 = Math.Max(0, (int)ltx);
        int y1 = Math.Max(0, (int)lty);
        int x2 = Math.Min(srcW - 1, (int)rbx);
        int y2 = Math.Min(srcH - 1, (int)rby);

        var roi = new Rect(x1, y1, Math.Max(1, x2 - x1 + 1), Math.Max(1, y2 - y1 + 1));

        using var region = new Mat(frame, roi);
        var resized = new Mat();
        Cv2.Resize(region, resized, new Size(InputSize, InputSize));
        return resized;
    }

    private static (double, double, double) Softmax(float a, float b, float c)
    {
        double max = Math.Max(a, Math.Max(b, c));
        double ea = Math.Exp(a - max);
        double eb = Math.Exp(b - max);
        double ec = Math.Exp(c - max);
        double sum = ea + eb + ec;
        return (ea / sum, eb / sum, ec / sum);
    }

    public void Dispose()
    {
        _netV2?.Dispose();
        _netV1Se?.Dispose();
        GC.SuppressFinalize(this);
    }
}
