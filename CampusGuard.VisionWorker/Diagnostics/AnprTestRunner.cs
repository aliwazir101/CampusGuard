using CampusGuard.Infrastructure.AI.Anpr;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
using Serilog;
using Serilog.Extensions.Logging;

namespace CampusGuard.VisionWorker.Diagnostics;

/// <summary>
/// Offline ANPR validation:
///   dotnet run --project CampusGuard.VisionWorker -- --anpr-test "C:\plates"
/// Runs the full engine on every image in the folder and prints detection
/// scores + OCR reads, so the C# port can be regression-checked against
/// the Python-validated reference outputs BEFORE any pipeline wiring.
/// Close-up plate photos (plate fills the frame) are out-of-distribution
/// for the detector, so when nothing is detected the whole image is OCR'd
/// directly - matching how the reference harness validated those samples.
/// </summary>
public static class AnprTestRunner
{
    private static readonly string[] Patterns = { "*.jpg", "*.jpeg", "*.png", "*.bmp" };

    public static int Run(string folder)
    {
        if (!Directory.Exists(folder))
        {
            Log.Error("ANPR test folder not found: {Folder}", folder);
            return 1;
        }

        string aiDir = Path.Combine(AppContext.BaseDirectory, "AI");
        string lpd = Path.Combine(aiDir, "license_plate_detection_lpd_yunet_2023mar.onnx");
        string crnn = Path.Combine(aiDir, "text_recognition_CRNN_EN_2021sep.onnx");

        Log.Information("ANPR engine test. Models: {Dir}", aiDir);

        var loggerFactory = LoggerFactory.Create(b => b.AddSerilog());
        var engineLogger = loggerFactory.CreateLogger<AnprEngine>();
        var readerLogger = loggerFactory.CreateLogger<CrnnPlateReader>();

        using var engine = new AnprEngine(lpd, crnn, confThreshold: 0.60f, engineLogger);
        using var reader = new CrnnPlateReader(crnn, readerLogger);
        var splitter = new PlateLineSplitter(reader);

        var files = Patterns
            .SelectMany(p => Directory.GetFiles(folder, p))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (files.Count == 0)
        {
            Log.Warning("No images (*.jpg/*.jpeg/*.png/*.bmp) in {Folder}", folder);
            return 1;
        }

        foreach (string file in files)
        {
            using var image = Cv2.ImRead(file, ImreadModes.Color);

            if (image.Empty())
            {
                Log.Warning("Unreadable image skipped: {File}", Path.GetFileName(file));
                continue;
            }

            Log.Information("== {Name} ({W}x{H}) ==",
                Path.GetFileName(file), image.Width, image.Height);

            var plates = engine.Analyze(image);

            if (plates.Count == 0)
            {
                // Close-up sample: OCR the whole image directly.
                string naive = reader.ReadFullImage(image);
                var lines = splitter.ReadLines(image);

                Log.Information(
                    "   detections=0 -> direct OCR: naive=\"{Naive}\" lines=[{Lines}]",
                    naive, string.Join(", ", lines));
                continue;
            }

            int index = 0;

            foreach (var plate in plates)
            {
                index++;

                Log.Information(
                    "   plate {Idx}: score={Score:F2} box=({X},{Y} {W}x{H}) " +
                    "direct=\"{Direct}\" lines=[{Lines}] -> text=\"{Text}\"",
                    index, plate.Score,
                    plate.Box.X, plate.Box.Y, plate.Box.Width, plate.Box.Height,
                    plate.DirectText,
                    string.Join(", ", plate.Lines),
                    plate.Text);
            }
        }

        Log.Information("ANPR test complete: {Count} image(s).", files.Count);
        return 0;
    }
}
