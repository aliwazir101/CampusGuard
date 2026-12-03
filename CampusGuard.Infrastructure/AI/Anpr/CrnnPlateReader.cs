using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
using OpenCvSharp.Dnn;

namespace CampusGuard.Infrastructure.AI.Anpr;

/// <summary>
/// CRNN-EN text recognizer (OpenCV Zoo,
/// text_recognition_CRNN_EN_2021sep.onnx, Apache-2.0). Warps a quad
/// region to 100x32 grayscale, runs the network, and greedy-CTC-decodes
/// the 36-class alphanumeric output (0-9, a-z; blank collapse). Direct
/// port of the reference crnn.py - the plate text arrives uppercase and
/// stripped of dashes/spaces naturally (they are not in the charset),
/// which is exactly the normalized form we match plates by.
/// NOT thread-safe - one instance per pipeline.
/// </summary>
public sealed class CrnnPlateReader : IDisposable
{
    private const string Charset = "0123456789abcdefghijklmnopqrstuvwxyz";

    private static readonly Point2f[] TargetVertices =
    {
        new(0, 31),   // bottom-left
        new(0, 0),    // top-left
        new(99, 0),   // top-right
        new(99, 31)   // bottom-right
    };

    private readonly Net _net;
    private readonly ILogger? _logger;
    private bool _shapeLogged;

    public CrnnPlateReader(string modelPath, ILogger? logger = null)
    {
        _logger = logger;
        if (!File.Exists(modelPath))
            throw new FileNotFoundException("CRNN model not found.", modelPath);

        _net = Net.ReadNetFromONNX(modelPath)
            ?? throw new InvalidOperationException($"Could not load CRNN model: {modelPath}");
    }

    /// <summary>Reads text from a quad (order: bl, tl, tr, br) in the image.</summary>
    public string Read(Mat image, Point2f[] quadBlTlTrBr) =>
        ReadWithConfidence(image, quadBlTlTrBr).Text;

    /// <summary>
    /// R1: text plus greedy-CTC sequence confidence (softmax mean over the
    /// timesteps that emitted the kept characters; 0 for an empty read).
    /// </summary>
    public (string Text, double Confidence) ReadWithConfidence(Mat image, Point2f[] quadBlTlTrBr)
    {
        using var transform = Cv2.GetPerspectiveTransform(quadBlTlTrBr, TargetVertices);
        using var warped = new Mat();
        Cv2.WarpPerspective(image, warped, transform, new Size(100, 32));

        using var gray = new Mat();
        Cv2.CvtColor(warped, gray, ColorConversionCodes.BGR2GRAY);

        // Reference: blobFromImage(gray, scalefactor=1/127.5, mean=127.5).
        using var blob = CvDnn.BlobFromImage(
            gray, 1.0 / 127.5, new Size(100, 32),
            new Scalar(127.5), swapRB: false, crop: false);

        _net.SetInput(blob);

        using var output = _net.Forward();

        // The reference indexes outputBlob[i][0] implying 3 dims
        // (T,1,37); some ONNX exporters/bindings instead surface a
        // 2-dim (T,37) Mat with the singleton batch dim squeezed.
        // Support both shapes explicitly rather than assume one -
        // an earlier version assumed 3D unconditionally, which on a
        // squeezed 2D output silently produced classes=0 and every
        // read came back empty.
        int dims = output.Dims;
        int timesteps = output.Size(0);
        int classes = dims >= 3 ? output.Size(dims - 1) : output.Size(1);

        if (!_shapeLogged)
        {
            _shapeLogged = true;
            _logger?.LogInformation(
                "CRNN output shape: dims={Dims} size0={S0} size1={S1} " +
                "size(last)={SLast} -> timesteps={T} classes={C}",
                dims, output.Size(0), dims > 1 ? output.Size(1) : -1,
                output.Size(dims - 1), timesteps, classes);
        }

        if (classes <= 1)
        {
            _logger?.LogWarning(
                "CRNN output has {Classes} class column(s) - expected 37; " +
                "returning empty read for this crop.", classes);
            return ("", 0);
        }

        // Mat.GetArray(out float[]) sizes its buffer from Rows*Cols,
        // which is only meaningful for 2-dim Mats. This output is
        // genuinely 3-dim (confirmed by the shape log above), and on
        // an N>2 Mat GetArray silently returned a 1-element array -
        // every timestep then read out-of-bounds-safe-but-wrong data,
        // decoded to blank, and the whole read collapsed to "".
        // Total() gives the correct element count for ANY
        // dimensionality; Marshal.Copy reads exactly that many floats
        // straight from the native buffer, bypassing GetArray's
        // Rows/Cols assumption entirely.
        int total = (int)output.Total();
        var data = new float[total];
        Marshal.Copy(output.Data, data, 0, total);

        if (data.Length < timesteps * classes)
        {
            _logger?.LogWarning(
                "CRNN output buffer too short: {Len} floats for " +
                "{T}x{C} - returning empty read.", data.Length, timesteps, classes);
            return ("", 0);
        }

        return CtcGreedyDecoder.Decode(data, timesteps, classes, Charset);
    }

    /// <summary>Reads an entire crop (its full rectangle as the quad).</summary>
    public string ReadFullImage(Mat crop) => ReadFullImageWithConfidence(crop).Text;

    /// <summary>R1: full-crop read with sequence confidence.</summary>
    public (string Text, double Confidence) ReadFullImageWithConfidence(Mat crop)
    {
        var quad = new[]
        {
            new Point2f(0, crop.Height - 1),
            new Point2f(0, 0),
            new Point2f(crop.Width - 1, 0),
            new Point2f(crop.Width - 1, crop.Height - 1)
        };

        return ReadWithConfidence(crop, quad);
    }

    public void Dispose() => _net.Dispose();
}

/// <summary>
/// R1: greedy CTC decode with sequence confidence, extracted pure so the
/// collapse rules and confidence math are unit-testable without a model.
/// Class 0 is the CTC blank; class i maps to charset[i-1]. Confidence is
/// the mean softmax probability of the argmax at the timesteps that
/// emitted the kept (non-blank, non-repeat) characters.
/// </summary>
public static class CtcGreedyDecoder
{
    public static (string Text, double Confidence) Decode(
        float[] data, int timesteps, int classes, string charset)
    {
        if (timesteps <= 0 || classes <= 1 || data.Length < timesteps * classes)
            return ("", 0);

        var bestIdx = new int[timesteps];
        var bestProb = new double[timesteps];

        for (int t = 0; t < timesteps; t++)
        {
            int offset = t * classes;
            int best = 0;
            float bestVal = float.MinValue;

            for (int c = 0; c < classes; c++)
            {
                float v = data[offset + c];
                if (v > bestVal) { bestVal = v; best = c; }
            }

            // Numerically stable softmax probability of the argmax.
            double denom = 0;
            for (int c = 0; c < classes; c++)
                denom += Math.Exp(data[offset + c] - bestVal);

            bestIdx[t] = best;
            bestProb[t] = denom > 0 ? 1.0 / denom : 0;
        }

        var text = new System.Text.StringBuilder();
        double probSum = 0;
        int kept = 0;

        for (int t = 0; t < timesteps; t++)
        {
            int idx = bestIdx[t];
            if (idx == 0)
                continue; // blank
            if (t > 0 && idx == bestIdx[t - 1])
                continue; // adjacent repeat over the RAW sequence
            if (idx - 1 >= charset.Length)
                continue; // defensive: class outside charset

            text.Append(charset[idx - 1]);
            probSum += bestProb[t];
            kept++;
        }

        if (kept == 0)
            return ("", 0);

        return (text.ToString().ToUpperInvariant(), probSum / kept);
    }
}
