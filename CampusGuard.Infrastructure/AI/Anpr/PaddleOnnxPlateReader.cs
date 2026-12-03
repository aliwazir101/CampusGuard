using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using OpenCvSharp;

namespace CampusGuard.Infrastructure.AI.Anpr;

public enum PlateShadowReadStatus
{
    Available,
    Disabled,
    ModelMissing,
    DictionaryMissing,
    DictionaryMismatch,
    InferenceFailed
}

public sealed record PlateShadowEnsembleEvidence(
    int Votes,
    int TotalVariants,
    string Mode)
{
    public bool IsExact => string.Equals(
        Mode,
        "exact",
        StringComparison.OrdinalIgnoreCase);
}

public sealed record PlateShadowRead(
    PlateShadowReadStatus Status,
    string Text,
    double Confidence,
    double LatencyMs,
    string ModelName,
    string? Detail = null,
    PlateShadowEnsembleEvidence? Ensemble = null)
{
    public bool IsAvailable => Status == PlateShadowReadStatus.Available;

    public static PlateShadowRead Unavailable(
        PlateShadowReadStatus status,
        string modelName,
        string? detail = null) =>
        new(status, string.Empty, 0, 0, modelName, detail);
}

public interface IPlateShadowReader
{
    bool IsAvailable { get; }
    string ModelName { get; }

    PlateShadowRead Read(
        Mat frame,
        IReadOnlyList<Point2f>? corners,
        Rect fallbackBox);
}

/// <summary>
/// Safe no-op reader used when shadow mode is disabled or its model assets
/// are not present. Production CRNN recognition continues unchanged.
/// </summary>
public sealed class DisabledPlateShadowReader : IPlateShadowReader
{
    private readonly PlateShadowReadStatus _status;
    private readonly string? _detail;

    public DisabledPlateShadowReader(
        PlateShadowReadStatus status,
        string modelName,
        string? detail = null)
    {
        _status = status;
        ModelName = modelName;
        _detail = detail;
    }

    public bool IsAvailable => false;
    public string ModelName { get; }

    public PlateShadowRead Read(
        Mat frame,
        IReadOnlyList<Point2f>? corners,
        Rect fallbackBox) =>
        PlateShadowRead.Unavailable(_status, ModelName, _detail);
}

public sealed record PaddleCtcOutputCandidate(
    string OutputName,
    PaddleCtcLayout Layout,
    IReadOnlyList<string> Dictionary,
    bool AppendedSpace,
    int Rank)
{
    public bool IsValid => Layout.IsValid;
}

/// <summary>
/// Selects the CTC tensor from exported PaddleOCR recognition models. It
/// supports both plate-specific dictionaries (blank + dictionary) and the
/// standard PaddleOCR dictionary convention (blank + dictionary + space).
/// </summary>
public static class PaddleCtcOutputSelector
{
    public static PaddleCtcOutputCandidate? Select(
        IEnumerable<(string Name, IReadOnlyList<int> Dimensions)> outputs,
        IReadOnlyList<string> dictionaryLines,
        string? preferredOutputName = null)
    {
        if (dictionaryLines.Count == 0)
            return null;

        string[] customDictionary = dictionaryLines.ToArray();
        string[] paddleDictionary = dictionaryLines.Concat(new[] { " " }).ToArray();
        var candidates = new List<PaddleCtcOutputCandidate>();

        foreach ((string name, IReadOnlyList<int> dimensions) in outputs)
        {
            AddCandidate(name, dimensions, customDictionary, false, preferredOutputName, candidates);
            AddCandidate(name, dimensions, paddleDictionary, true, preferredOutputName, candidates);
        }

        return candidates
            .OrderByDescending(candidate => candidate.Rank)
            .ThenBy(candidate => candidate.OutputName, StringComparer.Ordinal)
            .FirstOrDefault();
    }

    private static void AddCandidate(
        string outputName,
        IReadOnlyList<int> dimensions,
        IReadOnlyList<string> dictionary,
        bool appendedSpace,
        string? preferredOutputName,
        ICollection<PaddleCtcOutputCandidate> candidates)
    {
        PaddleCtcLayout layout = PaddleCtcDecoder.ResolveLayout(
            dimensions,
            dictionary.Count + 1);

        if (!layout.IsValid)
            return;

        int rank = 0;
        if (string.Equals(outputName, preferredOutputName, StringComparison.Ordinal))
            rank += 100;
        if (outputName.Contains("ctc", StringComparison.OrdinalIgnoreCase))
            rank += 20;
        if (outputName.Contains("softmax", StringComparison.OrdinalIgnoreCase) ||
            outputName.Contains("output", StringComparison.OrdinalIgnoreCase))
            rank += 10;
        if (dimensions.Count == 3)
            rank += 8;
        if (layout.ClassAxis == dimensions.Count - 1)
            rank += 4;
        if (appendedSpace)
            rank += 2;

        candidates.Add(new PaddleCtcOutputCandidate(
            outputName,
            layout,
            dictionary,
            appendedSpace,
            rank));
    }
}

/// <summary>
/// Generic PaddleOCR CTC recognition runner. U20.1 introduced it as a
/// diagnostic shadow reader; U20.3 allows the VisionWorker caller to promote
/// only strict multi-variant, multi-frame evidence while this component stays
/// side-effect free.
/// </summary>
public sealed class PaddleOnnxPlateReader : IPlateShadowReader, IDisposable
{
    private readonly InferenceSession _session;
    private readonly string[] _dictionaryLines;
    private readonly string _inputName;
    private readonly string? _preferredOutputName;
    private readonly int _inputHeight;
    private readonly int _maxInputWidth;
    private readonly bool _preprocessingEnsembleEnabled;
    private readonly int _ensembleMinimumVotes;
    private readonly double _ensembleMinimumAverageConfidence;
    private readonly bool _ensembleRequireLetterAndDigit;
    private readonly ILogger? _logger;
    private readonly object _disposeGate = new();
    private bool _disposed;

    public PaddleOnnxPlateReader(
        string modelPath,
        string dictionaryPath,
        int inputHeight = 48,
        int maxInputWidth = 320,
        int intraOpThreads = 2,
        ILogger? logger = null,
        bool preprocessingEnsembleEnabled = true,
        int ensembleMinimumVotes = 2,
        double ensembleMinimumAverageConfidence = 0.25,
        bool ensembleRequireLetterAndDigit = true)
    {
        _logger = logger;

        if (!File.Exists(modelPath))
            throw new FileNotFoundException("Paddle OCR ONNX model not found.", modelPath);

        if (!File.Exists(dictionaryPath))
            throw new FileNotFoundException("Paddle OCR dictionary not found.", dictionaryPath);

        _dictionaryLines = PaddleDictionaryLoader.Load(dictionaryPath);
        _inputHeight = Math.Clamp(inputHeight, 16, 256);
        _maxInputWidth = Math.Clamp(maxInputWidth, _inputHeight, 2048);
        _preprocessingEnsembleEnabled = preprocessingEnsembleEnabled;
        _ensembleMinimumVotes = Math.Max(2, ensembleMinimumVotes);
        _ensembleMinimumAverageConfidence = Math.Clamp(
            ensembleMinimumAverageConfidence,
            0,
            1);
        _ensembleRequireLetterAndDigit = ensembleRequireLetterAndDigit;

        var options = new SessionOptions
        {
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
            IntraOpNumThreads = Math.Max(1, intraOpThreads),
            InterOpNumThreads = 1,
            ExecutionMode = ExecutionMode.ORT_SEQUENTIAL
        };

        _session = new InferenceSession(modelPath, options);
        _inputName = _session.InputMetadata.Keys.FirstOrDefault()
            ?? throw new InvalidOperationException("Paddle OCR model exposes no input tensor.");

        // Metadata can contain dynamic time dimensions. Select a preferred
        // output when enough static information is available, then revalidate
        // the concrete tensors after inference.
        _preferredOutputName = SelectPreferredMetadataOutput(
            _session.OutputMetadata,
            _dictionaryLines);

        ModelName = Path.GetFileNameWithoutExtension(modelPath);

        string outputs = string.Join(", ", _session.OutputMetadata.Select(pair =>
            $"{pair.Key}=[{string.Join(',', pair.Value.Dimensions)}]"));

        _logger?.LogInformation(
            "ANPR SHADOW model loaded: {Model}; dictionaryLines={Characters}; input={Input}; preferredOutput={Output}; outputs={Outputs}; height={Height}; width={Width}; preprocessing={Preprocessing}; minimumVotes={MinimumVotes}; mode=side-effect-free-reader; controlled promotion is enforced by VisionWorker.",
            ModelName,
            _dictionaryLines.Length,
            _inputName,
            _preferredOutputName ?? "runtime-select",
            outputs,
            _inputHeight,
            _maxInputWidth,
            _preprocessingEnsembleEnabled ? "black-plate-ensemble" : "original-only",
            _ensembleMinimumVotes);
    }

    public bool IsAvailable => !_disposed;
    public string ModelName { get; }

    public PlateShadowRead Read(
        Mat frame,
        IReadOnlyList<Point2f>? corners,
        Rect fallbackBox)
    {
        if (_disposed)
        {
            return PlateShadowRead.Unavailable(
                PlateShadowReadStatus.Disabled,
                ModelName,
                "Reader has been disposed.");
        }

        var totalStopwatch = Stopwatch.StartNew();

        try
        {
            using Mat crop = ExtractPlate(frame, corners, fallbackBox);
            if (crop.Empty())
            {
                return PlateShadowRead.Unavailable(
                    PlateShadowReadStatus.InferenceFailed,
                    ModelName,
                    "Plate crop is empty.");
            }

            if (!_preprocessingEnsembleEnabled)
            {
                PlateShadowVariantObservation original = RunVariant(
                    "original",
                    crop);
                totalStopwatch.Stop();

                return new PlateShadowRead(
                    original.Status,
                    NormalizePlateText(original.Text),
                    original.Confidence,
                    totalStopwatch.Elapsed.TotalMilliseconds,
                    ModelName,
                    original.Detail);
            }

            IReadOnlyList<PlateShadowPreprocessingVariant> variants =
                PlateShadowPreprocessing.Create(crop);
            var observations = new List<PlateShadowVariantObservation>(
                variants.Count);

            try
            {
                foreach (PlateShadowPreprocessingVariant variant in variants)
                    observations.Add(RunVariant(variant.Name, variant.Image));
            }
            finally
            {
                foreach (PlateShadowPreprocessingVariant variant in variants)
                    variant.Dispose();
            }

            totalStopwatch.Stop();

            if (observations.All(item =>
                    item.Status != PlateShadowReadStatus.Available))
            {
                string failures = string.Join(", ", observations.Select(item =>
                    $"{item.Variant}:{item.Detail ?? item.Status.ToString()}"));

                return new PlateShadowRead(
                    PlateShadowReadStatus.InferenceFailed,
                    string.Empty,
                    0,
                    totalStopwatch.Elapsed.TotalMilliseconds,
                    ModelName,
                    $"all ensemble variants failed; {failures}");
            }

            PlateShadowEnsembleDecision decision =
                PlateShadowEnsembleSelector.Select(
                    observations,
                    _ensembleMinimumVotes,
                    _ensembleMinimumAverageConfidence,
                    _ensembleRequireLetterAndDigit);

            return new PlateShadowRead(
                PlateShadowReadStatus.Available,
                decision.Text,
                decision.Confidence,
                totalStopwatch.Elapsed.TotalMilliseconds,
                ModelName,
                decision.Detail,
                new PlateShadowEnsembleEvidence(
                    decision.Votes,
                    observations.Count,
                    decision.Mode));
        }
        catch (Exception ex)
        {
            totalStopwatch.Stop();
            _logger?.LogWarning(
                ex,
                "ANPR SHADOW ensemble inference failed for {Model}.",
                ModelName);

            return new PlateShadowRead(
                PlateShadowReadStatus.InferenceFailed,
                string.Empty,
                0,
                totalStopwatch.Elapsed.TotalMilliseconds,
                ModelName,
                ex.Message);
        }
    }

    private PlateShadowVariantObservation RunVariant(
        string variantName,
        Mat crop)
    {
        var stopwatch = Stopwatch.StartNew();

        try
        {
            DenseTensor<float> input = BuildInputTensor(crop);
            using var results = _session.Run(new[]
            {
                NamedOnnxValue.CreateFromTensor(_inputName, input)
            });

            var tensors = new List<(string Name, Tensor<float> Tensor, int[] Dimensions)>();
            foreach (DisposableNamedOnnxValue value in results)
            {
                try
                {
                    Tensor<float> tensor = value.AsTensor<float>();
                    tensors.Add((value.Name, tensor, tensor.Dimensions.ToArray()));
                }
                catch (Exception)
                {
                    // Ignore non-float auxiliary outputs. A compatible CTC
                    // float tensor is required below.
                }
            }

            PaddleCtcOutputCandidate? selected = PaddleCtcOutputSelector.Select(
                tensors.Select(item =>
                    (item.Name, (IReadOnlyList<int>)item.Dimensions)),
                _dictionaryLines,
                _preferredOutputName);

            if (selected == null)
            {
                stopwatch.Stop();
                string shapes = tensors.Count == 0
                    ? "no float tensors"
                    : string.Join(", ", tensors.Select(item =>
                        $"{item.Name}=[{string.Join(',', item.Dimensions)}]"));
                int customClasses = _dictionaryLines.Length + 1;
                int paddleClasses = _dictionaryLines.Length + 2;

                return new PlateShadowVariantObservation(
                    variantName,
                    string.Empty,
                    0,
                    stopwatch.Elapsed.TotalMilliseconds,
                    PlateShadowReadStatus.DictionaryMismatch,
                    $"No CTC output matches class counts {customClasses} or {paddleClasses}; outputs: {shapes}.");
            }

            (string Name, Tensor<float> Tensor, int[] Dimensions) selectedTensor =
                tensors.First(item => string.Equals(
                    item.Name,
                    selected.OutputName,
                    StringComparison.Ordinal));

            float[] canonical = PaddleCtcDecoder.ToTimeMajor(
                selectedTensor.Tensor.ToArray(),
                selectedTensor.Dimensions,
                selected.Layout);

            (string text, double confidence) = PaddleCtcDecoder.Decode(
                canonical,
                selected.Layout.Timesteps,
                selected.Layout.Classes,
                selected.Dictionary);

            stopwatch.Stop();

            return new PlateShadowVariantObservation(
                variantName,
                NormalizePlateText(text),
                confidence,
                stopwatch.Elapsed.TotalMilliseconds,
                PlateShadowReadStatus.Available,
                $"output={selected.OutputName}; classes={selected.Layout.Classes}; appendedSpace={selected.AppendedSpace}");
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            _logger?.LogDebug(
                ex,
                "ANPR SHADOW variant {Variant} failed for {Model}.",
                variantName,
                ModelName);

            return new PlateShadowVariantObservation(
                variantName,
                string.Empty,
                0,
                stopwatch.Elapsed.TotalMilliseconds,
                PlateShadowReadStatus.InferenceFailed,
                ex.Message);
        }
    }

    private DenseTensor<float> BuildInputTensor(Mat crop)
    {
        double ratio = crop.Width / (double)Math.Max(1, crop.Height);
        int tensorWidth = ResolveInputWidth();
        int resizedWidth = Math.Clamp(
            (int)Math.Ceiling(_inputHeight * ratio),
            1,
            tensorWidth);

        using var resized = new Mat();
        Cv2.Resize(
            crop,
            resized,
            new Size(resizedWidth, _inputHeight),
            interpolation: InterpolationFlags.Linear);

        var tensor = new DenseTensor<float>(new[]
        {
            1, 3, _inputHeight, tensorWidth
        });

        for (int y = 0; y < _inputHeight; y++)
        {
            for (int x = 0; x < resizedWidth; x++)
            {
                // OpenCV stores BGR. PaddleOCR recognition preprocessing also
                // expects BGR order normalized to [-1, 1].
                Vec3b pixel = resized.At<Vec3b>(y, x);
                tensor[0, 0, y, x] = NormalizeChannel(pixel.Item0);
                tensor[0, 1, y, x] = NormalizeChannel(pixel.Item1);
                tensor[0, 2, y, x] = NormalizeChannel(pixel.Item2);
            }
        }

        // Unused columns remain zero, matching PaddleOCR/RapidOCR padded
        // recognition batches after normalization.
        return tensor;
    }

    private int ResolveInputWidth()
    {
        NodeMetadata metadata = _session.InputMetadata[_inputName];
        int[] dimensions = metadata.Dimensions;

        if (dimensions.Length >= 4 && dimensions[3] > 0)
            return Math.Clamp(dimensions[3], 8, _maxInputWidth);

        return _maxInputWidth;
    }

    private static string? SelectPreferredMetadataOutput(
        IReadOnlyDictionary<string, NodeMetadata> metadata,
        IReadOnlyList<string> dictionaryLines)
    {
        var compatible = new List<(string Name, int Rank)>();
        int customClasses = dictionaryLines.Count + 1;
        int paddleClasses = dictionaryLines.Count + 2;

        foreach ((string name, NodeMetadata node) in metadata)
        {
            int[] dimensions = node.Dimensions;
            bool classCompatible = dimensions.Contains(customClasses) ||
                dimensions.Contains(paddleClasses);
            if (!classCompatible)
                continue;

            int rank = dimensions.Length == 3 ? 10 : 0;
            if (name.Contains("ctc", StringComparison.OrdinalIgnoreCase))
                rank += 20;
            if (name.Contains("softmax", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("output", StringComparison.OrdinalIgnoreCase))
                rank += 5;
            compatible.Add((name, rank));
        }

        return compatible
            .OrderByDescending(item => item.Rank)
            .ThenBy(item => item.Name, StringComparer.Ordinal)
            .Select(item => item.Name)
            .FirstOrDefault();
    }

    private static float NormalizeChannel(byte value) =>
        value / 255.0f / 0.5f - 1.0f;

    private static Mat ExtractPlate(
        Mat frame,
        IReadOnlyList<Point2f>? corners,
        Rect fallbackBox)
    {
        if (corners is { Count: 4 })
        {
            Point2f bl = corners[0];
            Point2f tl = corners[1];
            Point2f tr = corners[2];
            Point2f br = corners[3];

            double top = Distance(tl, tr);
            double bottom = Distance(bl, br);
            double left = Distance(tl, bl);
            double right = Distance(tr, br);
            int width = Math.Clamp((int)Math.Round(Math.Max(top, bottom)), 32, 1024);
            int height = Math.Clamp((int)Math.Round(Math.Max(left, right)), 16, 512);

            var target = new[]
            {
                new Point2f(0, height - 1),
                new Point2f(0, 0),
                new Point2f(width - 1, 0),
                new Point2f(width - 1, height - 1)
            };

            using var transform = Cv2.GetPerspectiveTransform(corners.ToArray(), target);
            var warped = new Mat();
            Cv2.WarpPerspective(frame, warped, transform, new Size(width, height));
            return warped;
        }

        Rect frameRect = new(0, 0, frame.Width, frame.Height);
        Rect clamped = Rect.Intersect(fallbackBox, frameRect);
        if (clamped.Width < 2 || clamped.Height < 2)
            return new Mat();

        return new Mat(frame, clamped).Clone();
    }

    private static double Distance(Point2f a, Point2f b)
    {
        double dx = a.X - b.X;
        double dy = a.Y - b.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    public static string NormalizePlateText(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;

        string decomposed = value.Normalize(System.Text.NormalizationForm.FormKD);

        return new string(decomposed
            .Where(ch =>
            {
                System.Globalization.UnicodeCategory category =
                    System.Globalization.CharUnicodeInfo.GetUnicodeCategory(ch);

                return category != System.Globalization.UnicodeCategory.NonSpacingMark &&
                    category != System.Globalization.UnicodeCategory.SpacingCombiningMark &&
                    category != System.Globalization.UnicodeCategory.EnclosingMark;
            })
            .Select(char.ToUpperInvariant)
            .Where(ch => (ch >= 'A' && ch <= 'Z') || (ch >= '0' && ch <= '9'))
            .ToArray());
    }

    public void Dispose()
    {
        lock (_disposeGate)
        {
            if (_disposed)
                return;

            _disposed = true;
            _session.Dispose();
        }
    }
}

public static class PaddleDictionaryLoader
{
    public static string[] Load(string path)
    {
        string content = File.ReadAllText(path);
        if (string.IsNullOrWhiteSpace(content))
            throw new InvalidDataException("Paddle OCR dictionary is empty.");

        string[] lines = content
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Split('\n');

        if (lines.Length > 0 && lines[^1].Length == 0)
            lines = lines[..^1];

        string[] dictionary = lines
            .Select(line => line.TrimEnd())
            .ToArray();

        if (dictionary.Length == 0 || dictionary.All(string.IsNullOrEmpty))
            throw new InvalidDataException("Paddle OCR dictionary contains no tokens.");

        return dictionary;
    }
}

public readonly record struct PaddleCtcLayout(
    int Timesteps,
    int Classes,
    int TimeAxis,
    int ClassAxis,
    bool IsValid)
{
    public static PaddleCtcLayout Invalid => new(0, 0, -1, -1, false);
}

/// <summary>Pure layout normalization and greedy CTC decoding for tests.</summary>
public static class PaddleCtcDecoder
{
    public static PaddleCtcLayout ResolveLayout(
        IReadOnlyList<int> dimensions,
        int expectedClasses)
    {
        if (dimensions.Count < 2 || expectedClasses <= 1)
            return PaddleCtcLayout.Invalid;

        int classAxis = -1;
        for (int i = dimensions.Count - 1; i >= 0; i--)
        {
            if (dimensions[i] == expectedClasses)
            {
                classAxis = i;
                break;
            }
        }

        if (classAxis < 0)
            return PaddleCtcLayout.Invalid;

        int timeAxis = -1;
        int best = -1;
        for (int i = 0; i < dimensions.Count; i++)
        {
            if (i == classAxis || dimensions[i] <= 1)
                continue;

            if (dimensions[i] > best)
            {
                best = dimensions[i];
                timeAxis = i;
            }
        }

        if (timeAxis < 0)
            return PaddleCtcLayout.Invalid;

        return new PaddleCtcLayout(
            dimensions[timeAxis],
            dimensions[classAxis],
            timeAxis,
            classAxis,
            true);
    }

    public static float[] ToTimeMajor(
        IReadOnlyList<float> raw,
        IReadOnlyList<int> dimensions,
        PaddleCtcLayout layout)
    {
        if (!layout.IsValid)
            return Array.Empty<float>();

        int total = 1;
        foreach (int dimension in dimensions)
            total *= Math.Max(1, dimension);

        if (raw.Count < total)
            return Array.Empty<float>();

        var output = new float[layout.Timesteps * layout.Classes];
        var indices = new int[dimensions.Count];
        var strides = BuildStrides(dimensions);

        for (int t = 0; t < layout.Timesteps; t++)
        {
            indices[layout.TimeAxis] = t;
            for (int c = 0; c < layout.Classes; c++)
            {
                indices[layout.ClassAxis] = c;
                int source = 0;
                for (int axis = 0; axis < dimensions.Count; axis++)
                    source += indices[axis] * strides[axis];

                output[t * layout.Classes + c] = raw[source];
            }
        }

        return output;
    }

    public static (string Text, double Confidence) Decode(
        IReadOnlyList<float> timeMajor,
        int timesteps,
        int classes,
        IReadOnlyList<string> dictionary)
    {
        if (timesteps <= 0 || classes <= 1 ||
            dictionary.Count + 1 != classes ||
            timeMajor.Count < timesteps * classes)
        {
            return (string.Empty, 0);
        }

        var bestIndices = new int[timesteps];
        var bestProbabilities = new double[timesteps];

        for (int t = 0; t < timesteps; t++)
        {
            int offset = t * classes;
            int best = 0;
            float max = float.MinValue;
            bool probabilityLike = true;
            double sum = 0;

            for (int c = 0; c < classes; c++)
            {
                float value = timeMajor[offset + c];
                if (value < -0.0001f || value > 1.0001f)
                    probabilityLike = false;
                sum += value;

                if (value > max)
                {
                    max = value;
                    best = c;
                }
            }

            bestIndices[t] = best;

            if (probabilityLike && sum is > 0.95 and < 1.05)
            {
                bestProbabilities[t] = Math.Clamp(max, 0, 1);
            }
            else
            {
                double denominator = 0;
                for (int c = 0; c < classes; c++)
                    denominator += Math.Exp(timeMajor[offset + c] - max);

                bestProbabilities[t] = denominator > 0
                    ? 1.0 / denominator
                    : 0;
            }
        }

        var text = new System.Text.StringBuilder();
        double confidenceSum = 0;
        int kept = 0;

        for (int t = 0; t < timesteps; t++)
        {
            int index = bestIndices[t];
            if (index == 0)
                continue;
            if (t > 0 && index == bestIndices[t - 1])
                continue;
            if (index - 1 >= dictionary.Count)
                continue;

            text.Append(dictionary[index - 1]);
            confidenceSum += bestProbabilities[t];
            kept++;
        }

        return kept == 0
            ? (string.Empty, 0)
            : (text.ToString(), confidenceSum / kept);
    }

    private static int[] BuildStrides(IReadOnlyList<int> dimensions)
    {
        var strides = new int[dimensions.Count];
        int stride = 1;
        for (int i = dimensions.Count - 1; i >= 0; i--)
        {
            strides[i] = stride;
            stride *= Math.Max(1, dimensions[i]);
        }

        return strides;
    }
}
