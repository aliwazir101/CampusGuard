using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using CampusGuard.Infrastructure.AI.Anpr;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
using Serilog;
using Serilog.Extensions.Logging;

namespace CampusGuard.VisionWorker.Diagnostics;

public sealed record AnprBenchmarkOptions(
    string Folder,
    string? ManifestPath = null,
    string? OutputDirectory = null,
    string? PaddleModelPath = null,
    string? PaddleDictionaryPath = null,
    int PaddleInputHeight = 48,
    int PaddleMaxWidth = 320,
    int PaddleThreads = 2);

/// <summary>
/// U20 offline recognition benchmark. Input images must already be plate
/// crops; labels.csv maps file names to ground-truth text. Operational
/// databases and camera streams are never touched.
/// </summary>
public static class AnprBenchmarkRunner
{
    private static readonly string[] ImageExtensions =
        { ".jpg", ".jpeg", ".png", ".bmp", ".webp" };

    public static int Run(AnprBenchmarkOptions options)
    {
        string folder = Path.GetFullPath(options.Folder);
        if (!Directory.Exists(folder))
        {
            Log.Error("ANPR benchmark folder not found: {Folder}", folder);
            return 1;
        }

        string manifest = options.ManifestPath == null
            ? Path.Combine(folder, "labels.csv")
            : Path.GetFullPath(options.ManifestPath);

        if (!File.Exists(manifest))
        {
            WriteManifestTemplate(folder, manifest);
            Log.Error(
                "ANPR benchmark manifest is missing: {Manifest}. A template was created; fill expected plates and run again.",
                manifest);
            return 1;
        }

        string outputDirectory = options.OutputDirectory == null
            ? Path.Combine(folder, "benchmark-output")
            : Path.GetFullPath(options.OutputDirectory);
        Directory.CreateDirectory(outputDirectory);

        string aiDirectory = Path.Combine(AppContext.BaseDirectory, "AI");
        string crnnPath = Path.Combine(
            aiDirectory,
            "text_recognition_CRNN_EN_2021sep.onnx");
        string paddleModel = Path.GetFullPath(options.PaddleModelPath ??
            Path.Combine(aiDirectory, "PP-OCRv6", "PP-OCRv6_rec_small.onnx"));
        string paddleDictionary = Path.GetFullPath(options.PaddleDictionaryPath ??
            Path.Combine(aiDirectory, "PP-OCRv6", "ppocrv6_dict.txt"));

        if (!File.Exists(crnnPath))
        {
            Log.Error("Current CRNN model not found: {Path}", crnnPath);
            return 1;
        }

        if (!File.Exists(paddleModel) || !File.Exists(paddleDictionary))
        {
            Log.Error(
                "Paddle shadow assets are missing. Model={Model}; dictionary={Dictionary}",
                paddleModel,
                paddleDictionary);
            return 1;
        }

        IReadOnlyList<(string FileName, string Expected)> labels;
        try
        {
            labels = ReadManifest(manifest);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not read ANPR benchmark manifest: {Manifest}", manifest);
            return 1;
        }

        if (labels.Count == 0)
        {
            Log.Error("ANPR benchmark manifest contains no labelled samples.");
            return 1;
        }

        var loggerFactory = LoggerFactory.Create(builder => builder.AddSerilog());
        var crnnLogger = loggerFactory.CreateLogger<CrnnPlateReader>();
        var paddleLogger = loggerFactory.CreateLogger<PaddleOnnxPlateReader>();

        using var primary = new CrnnPlateReader(crnnPath, crnnLogger);
        using var shadow = new PaddleOnnxPlateReader(
            paddleModel,
            paddleDictionary,
            options.PaddleInputHeight,
            options.PaddleMaxWidth,
            options.PaddleThreads,
            paddleLogger);

        var samples = new List<AnprBenchmarkSample>(labels.Count);

        foreach ((string fileName, string expected) in labels)
        {
            string path = Path.Combine(folder, fileName);
            if (!File.Exists(path))
            {
                Log.Warning("Benchmark image missing: {File}", path);
                continue;
            }

            using var image = Cv2.ImRead(path, ImreadModes.Color);
            if (image.Empty())
            {
                Log.Warning("Unreadable benchmark image skipped: {File}", path);
                continue;
            }

            var primaryWatch = Stopwatch.StartNew();
            (string primaryText, double primaryConfidence) =
                primary.ReadFullImageWithConfidence(image);
            primaryWatch.Stop();

            var fullBox = new Rect(0, 0, image.Width, image.Height);
            PlateShadowRead shadowRead = shadow.Read(image, null, fullBox);

            var sample = new AnprBenchmarkSample(
                fileName,
                expected,
                AnprBenchmarkEvaluator.Normalize(primaryText),
                primaryConfidence,
                primaryWatch.Elapsed.TotalMilliseconds,
                AnprBenchmarkEvaluator.Normalize(shadowRead.Text),
                shadowRead.Confidence,
                shadowRead.LatencyMs,
                shadowRead.Status.ToString());

            samples.Add(sample);

            Log.Information(
                "ANPR BENCHMARK: {File} expected={Expected} primary={Primary} ({PrimaryConfidence:F2}, {PrimaryMs:F1}ms) shadow={Shadow} ({ShadowConfidence:F2}, {ShadowMs:F1}ms, {Status}).",
                fileName,
                AnprBenchmarkEvaluator.Normalize(expected),
                sample.PrimaryText,
                sample.PrimaryConfidence,
                sample.PrimaryLatencyMs,
                sample.ShadowText,
                sample.ShadowConfidence,
                sample.ShadowLatencyMs,
                sample.ShadowStatus);
        }

        if (samples.Count == 0)
        {
            Log.Error("No readable labelled benchmark samples were processed.");
            return 1;
        }

        AnprBenchmarkSummary summary = AnprBenchmarkEvaluator.Evaluate(samples);
        string stamp = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
        string csvPath = Path.Combine(outputDirectory, $"anpr-benchmark-{stamp}.csv");
        string jsonPath = Path.Combine(outputDirectory, $"anpr-benchmark-{stamp}.summary.json");

        WriteCsv(csvPath, samples);
        File.WriteAllText(
            jsonPath,
            JsonSerializer.Serialize(summary, new JsonSerializerOptions
            {
                WriteIndented = true,
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase
            }));

        Log.Information(
            "ANPR BENCHMARK SUMMARY: samples={Samples}; primary exact={PrimaryExact:P1}, char={PrimaryChar:P1}, avg={PrimaryAvg:F1}ms, p95={PrimaryP95:F1}ms; shadow exact={ShadowExact:P1}, char={ShadowChar:P1}, avg={ShadowAvg:F1}ms, p95={ShadowP95:F1}ms; agreements={Agreements}; disagreements={Disagreements}.",
            samples.Count,
            summary.Primary.ExactAccuracy,
            summary.Primary.CharacterAccuracy,
            summary.Primary.AverageLatencyMs,
            summary.Primary.P95LatencyMs,
            summary.Shadow.ExactAccuracy,
            summary.Shadow.CharacterAccuracy,
            summary.Shadow.AverageLatencyMs,
            summary.Shadow.P95LatencyMs,
            summary.Agreements,
            summary.Disagreements);

        Log.Information("ANPR benchmark CSV: {Path}", csvPath);
        Log.Information("ANPR benchmark summary: {Path}", jsonPath);
        return 0;
    }

    private static IReadOnlyList<(string FileName, string Expected)> ReadManifest(
        string path)
    {
        var result = new List<(string, string)>();
        int lineNumber = 0;

        foreach (string raw in File.ReadLines(path))
        {
            lineNumber++;
            if (string.IsNullOrWhiteSpace(raw))
                continue;

            IReadOnlyList<string> fields = ParseCsvLine(raw);
            if (fields.Count < 2)
                throw new InvalidDataException($"labels.csv line {lineNumber} must contain FileName,ExpectedPlate.");

            string file = fields[0].Trim();
            string expected = AnprBenchmarkEvaluator.Normalize(fields[1]);

            if (lineNumber == 1 &&
                string.Equals(file, "FileName", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (file.Length == 0 || expected.Length == 0)
                throw new InvalidDataException($"labels.csv line {lineNumber} has an empty file or expected plate.");

            result.Add((file, expected));
        }

        return result;
    }

    private static IReadOnlyList<string> ParseCsvLine(string line)
    {
        var fields = new List<string>();
        var field = new StringBuilder();
        bool quoted = false;

        for (int i = 0; i < line.Length; i++)
        {
            char ch = line[i];
            if (ch == '"')
            {
                if (quoted && i + 1 < line.Length && line[i + 1] == '"')
                {
                    field.Append('"');
                    i++;
                }
                else
                {
                    quoted = !quoted;
                }
            }
            else if (ch == ',' && !quoted)
            {
                fields.Add(field.ToString());
                field.Clear();
            }
            else
            {
                field.Append(ch);
            }
        }

        fields.Add(field.ToString());
        return fields;
    }

    private static void WriteManifestTemplate(string folder, string manifest)
    {
        var files = Directory.EnumerateFiles(folder)
            .Where(path => ImageExtensions.Contains(
                Path.GetExtension(path),
                StringComparer.OrdinalIgnoreCase))
            .Select(Path.GetFileName)
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var lines = new List<string> { "FileName,ExpectedPlate" };
        lines.AddRange(files.Select(file => $"{EscapeCsv(file ?? string.Empty)},"));
        File.WriteAllLines(manifest, lines, Encoding.UTF8);
    }

    private static void WriteCsv(
        string path,
        IReadOnlyList<AnprBenchmarkSample> samples)
    {
        var lines = new List<string>
        {
            "FileName,Expected,PrimaryText,PrimaryConfidence,PrimaryLatencyMs,ShadowText,ShadowConfidence,ShadowLatencyMs,ShadowStatus,PrimaryExact,ShadowExact"
        };

        foreach (AnprBenchmarkSample sample in samples)
        {
            string expected = AnprBenchmarkEvaluator.Normalize(sample.Expected);
            lines.Add(string.Join(",",
                EscapeCsv(sample.FileName),
                EscapeCsv(expected),
                EscapeCsv(sample.PrimaryText),
                sample.PrimaryConfidence.ToString("F6", CultureInfo.InvariantCulture),
                sample.PrimaryLatencyMs.ToString("F3", CultureInfo.InvariantCulture),
                EscapeCsv(sample.ShadowText),
                sample.ShadowConfidence.ToString("F6", CultureInfo.InvariantCulture),
                sample.ShadowLatencyMs.ToString("F3", CultureInfo.InvariantCulture),
                EscapeCsv(sample.ShadowStatus),
                expected == AnprBenchmarkEvaluator.Normalize(sample.PrimaryText) ? "1" : "0",
                expected == AnprBenchmarkEvaluator.Normalize(sample.ShadowText) ? "1" : "0"));
        }

        File.WriteAllLines(path, lines, Encoding.UTF8);
    }

    private static string EscapeCsv(string value) =>
        value.IndexOfAny(new[] { ',', '"', '\r', '\n' }) < 0
            ? value
            : $"\"{value.Replace("\"", "\"\"")}\"";
}
