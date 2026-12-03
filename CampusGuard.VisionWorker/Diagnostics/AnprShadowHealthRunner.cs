using CampusGuard.Infrastructure.AI.Anpr;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
using Serilog;
using Serilog.Extensions.Logging;

namespace CampusGuard.VisionWorker.Diagnostics;

/// <summary>
/// U20.1 end-to-end model health check. It loads the exact ONNX/dictionary
/// pair and performs one synthetic-crop inference without opening cameras,
/// the database or the production worker host.
/// </summary>
public static class AnprShadowHealthRunner
{
    public static int Run(string? modelOverride, string? dictionaryOverride)
    {
        string aiDirectory = Path.Combine(AppContext.BaseDirectory, "AI", "PP-OCRv6");
        string modelPath = Path.GetFullPath(modelOverride ??
            Path.Combine(aiDirectory, "PP-OCRv6_rec_small.onnx"));
        string dictionaryPath = Path.GetFullPath(dictionaryOverride ??
            Path.Combine(aiDirectory, "ppocrv6_dict.txt"));

        if (!File.Exists(modelPath))
        {
            Log.Error("ANPR SHADOW HEALTH FAILED: model missing at {Path}.", modelPath);
            return 1;
        }

        if (!File.Exists(dictionaryPath))
        {
            Log.Error("ANPR SHADOW HEALTH FAILED: dictionary missing at {Path}.", dictionaryPath);
            return 1;
        }

        try
        {
            using var loggerFactory = LoggerFactory.Create(builder => builder.AddSerilog());
            var logger = loggerFactory.CreateLogger<PaddleOnnxPlateReader>();
            using var reader = new PaddleOnnxPlateReader(
                modelPath,
                dictionaryPath,
                inputHeight: 48,
                maxInputWidth: 320,
                intraOpThreads: 2,
                logger);

            using var sample = new Mat(
                new Size(320, 96),
                MatType.CV_8UC3,
                Scalar.White);
            Cv2.PutText(
                sample,
                "BQE469",
                new Point(20, 68),
                HersheyFonts.HersheySimplex,
                1.8,
                Scalar.Black,
                3,
                LineTypes.AntiAlias);

            PlateShadowRead result = reader.Read(
                sample,
                corners: null,
                new Rect(0, 0, sample.Width, sample.Height));

            if (result.Status != PlateShadowReadStatus.Available)
            {
                Log.Error(
                    "ANPR SHADOW HEALTH FAILED: status={Status}; detail={Detail}.",
                    result.Status,
                    result.Detail);
                return 1;
            }

            if (!string.Equals(result.Text, "BQE469", StringComparison.Ordinal) ||
                result.Confidence <= 0)
            {
                Log.Error(
                    "ANPR SHADOW HEALTH FAILED: expected synthetic BQE469 but received '{Text}' at confidence {Confidence:F2}; detail={Detail}.",
                    result.Text,
                    result.Confidence,
                    result.Detail);
                return 1;
            }

            Log.Information(
                "ANPR SHADOW HEALTH PASSED: model={Model}; inference={Latency:F1}ms; syntheticText='{Text}'; confidence={Confidence:F2}; {Detail}. Production CRNN remains authoritative.",
                result.ModelName,
                result.LatencyMs,
                result.Text,
                result.Confidence,
                result.Detail);
            return 0;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "ANPR SHADOW HEALTH FAILED while loading or running the model.");
            return 1;
        }
    }
}
