using CampusGuard.Infrastructure.AI.Anpr;

namespace CampusGuard.Tests;

public sealed class AnprShadowBenchmarkTests
{
    private static readonly string[] Dictionary =
        "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789"
            .Select(ch => ch.ToString())
            .ToArray();

    [Fact]
    public void ResolvesStandardBatchTimeClassLayout()
    {
        PaddleCtcLayout layout = PaddleCtcDecoder.ResolveLayout(
            new[] { 1, 24, 37 },
            37);

        Assert.True(layout.IsValid);
        Assert.Equal(24, layout.Timesteps);
        Assert.Equal(37, layout.Classes);
        Assert.Equal(1, layout.TimeAxis);
        Assert.Equal(2, layout.ClassAxis);
    }

    [Fact]
    public void ResolvesTimeBatchClassLayout()
    {
        PaddleCtcLayout layout = PaddleCtcDecoder.ResolveLayout(
            new[] { 24, 1, 37 },
            37);

        Assert.True(layout.IsValid);
        Assert.Equal(0, layout.TimeAxis);
        Assert.Equal(2, layout.ClassAxis);
    }

    [Fact]
    public void RejectsDictionaryClassMismatch()
    {
        PaddleCtcLayout layout = PaddleCtcDecoder.ResolveLayout(
            new[] { 1, 24, 100 },
            37);

        Assert.False(layout.IsValid);
    }

    [Fact]
    public void ConvertsClassTimeOutputToTimeMajor()
    {
        int[] dimensions = { 1, 3, 2 };
        var layout = new PaddleCtcLayout(2, 3, 2, 1, true);
        float[] raw =
        {
            1, 4,
            2, 5,
            3, 6
        };

        float[] result = PaddleCtcDecoder.ToTimeMajor(raw, dimensions, layout);

        Assert.Equal(new float[] { 1, 2, 3, 4, 5, 6 }, result);
    }

    [Fact]
    public void CtcDecodeCollapsesBlankAndAdjacentRepeat()
    {
        string[] dictionary = { "A", "B" };
        float[] probabilities =
        {
            0.05f, 0.90f, 0.05f,
            0.05f, 0.90f, 0.05f,
            0.90f, 0.05f, 0.05f,
            0.05f, 0.05f, 0.90f
        };

        (string text, double confidence) = PaddleCtcDecoder.Decode(
            probabilities,
            4,
            3,
            dictionary);

        Assert.Equal("AB", text);
        Assert.InRange(confidence, 0.89, 0.91);
    }

    [Fact]
    public void CtcDecodeSupportsLogits()
    {
        string[] dictionary = { "A", "B" };
        float[] logits =
        {
            0, 5, 1,
            5, 0, 0,
            0, 1, 5
        };

        (string text, double confidence) = PaddleCtcDecoder.Decode(
            logits,
            3,
            3,
            dictionary);

        Assert.Equal("AB", text);
        Assert.InRange(confidence, 0.90, 1.0);
    }

    [Fact]
    public void CtcDecodeRejectsWrongDictionaryLength()
    {
        (string text, double confidence) = PaddleCtcDecoder.Decode(
            new float[12],
            4,
            3,
            new[] { "A" });

        Assert.Equal(string.Empty, text);
        Assert.Equal(0, confidence);
    }

    [Fact]
    public void BenchmarkNormalizerRemovesFormatting()
    {
        Assert.Equal(
            "BQE469",
            AnprBenchmarkEvaluator.Normalize(" bqe-469 "));
    }

    [Fact]
    public void LevenshteinCountsSingleCharacterConfusion()
    {
        Assert.Equal(
            1,
            AnprBenchmarkEvaluator.Levenshtein("BQE469", "BOE469"));
    }

    [Fact]
    public void BenchmarkComputesExactAndCharacterAccuracy()
    {
        var samples = new[]
        {
            new AnprBenchmarkSample(
                "one.jpg", "BQE469", "BOE469", 0.9, 5,
                "BQE469", 0.8, 7, "Available"),
            new AnprBenchmarkSample(
                "two.jpg", "ABC123", "ABC123", 0.9, 6,
                "ABC123", 0.8, 8, "Available")
        };

        AnprBenchmarkSummary summary = AnprBenchmarkEvaluator.Evaluate(samples);

        Assert.Equal(0.5, summary.Primary.ExactAccuracy, 6);
        Assert.Equal(1.0, summary.Shadow.ExactAccuracy, 6);
        Assert.Equal(1, summary.Primary.TotalEditDistance);
        Assert.Equal(0, summary.Shadow.TotalEditDistance);
    }

    [Fact]
    public void BenchmarkComputesP95Latency()
    {
        var samples = Enumerable.Range(1, 20)
            .Select(index => new AnprBenchmarkSample(
                $"{index}.jpg", "ABC123", "ABC123", 1, index,
                "ABC123", 1, index * 2, "Available"))
            .ToArray();

        AnprBenchmarkSummary summary = AnprBenchmarkEvaluator.Evaluate(samples);

        Assert.InRange(summary.Primary.P95LatencyMs, 19.0, 19.1);
        Assert.InRange(summary.Shadow.P95LatencyMs, 38.0, 38.1);
    }

    [Fact]
    public void DisabledShadowReaderNeverClaimsAvailability()
    {
        var reader = new DisabledPlateShadowReader(
            PlateShadowReadStatus.ModelMissing,
            "PP-OCRv6",
            "missing");

        Assert.False(reader.IsAvailable);
        Assert.Equal("PP-OCRv6", reader.ModelName);
    }

    [Fact]
    public void SelectsStandardPaddleDictionaryWithAppendedSpace()
    {
        string[] lines = { "A", "B" };

        PaddleCtcOutputCandidate? selected = PaddleCtcOutputSelector.Select(
            new[]
            {
                ("softmax_0.tmp_0", (IReadOnlyList<int>)new[] { 1, 24, 4 })
            },
            lines);

        PaddleCtcOutputCandidate value = Assert.IsType<PaddleCtcOutputCandidate>(selected);
        Assert.True(value.AppendedSpace);
        Assert.Equal(4, value.Layout.Classes);
        Assert.Equal(new[] { "A", "B", " " }, value.Dictionary.ToArray());
    }

    [Fact]
    public void SelectsPlateSpecificDictionaryWithoutAppendedSpace()
    {
        string[] lines = { "A", "B" };

        PaddleCtcOutputCandidate? selected = PaddleCtcOutputSelector.Select(
            new[]
            {
                ("output", (IReadOnlyList<int>)new[] { 1, 24, 3 })
            },
            lines);

        PaddleCtcOutputCandidate value = Assert.IsType<PaddleCtcOutputCandidate>(selected);
        Assert.False(value.AppendedSpace);
        Assert.Equal(3, value.Layout.Classes);
        Assert.Equal(lines, value.Dictionary.ToArray());
    }

    [Fact]
    public void OutputSelectorIgnoresIncompatibleAuxiliaryOutput()
    {
        string[] lines = { "A", "B" };

        PaddleCtcOutputCandidate? selected = PaddleCtcOutputSelector.Select(
            new[]
            {
                ("auxiliary", (IReadOnlyList<int>)new[] { 1, 8, 99 }),
                ("ctc_output", (IReadOnlyList<int>)new[] { 1, 24, 4 })
            },
            lines);

        PaddleCtcOutputCandidate value = Assert.IsType<PaddleCtcOutputCandidate>(selected);
        Assert.Equal("ctc_output", value.OutputName);
    }

    [Fact]
    public void OutputSelectorPrefersNamedCompatibleOutput()
    {
        string[] lines = { "A", "B" };

        PaddleCtcOutputCandidate? selected = PaddleCtcOutputSelector.Select(
            new[]
            {
                ("first", (IReadOnlyList<int>)new[] { 1, 24, 4 }),
                ("preferred", (IReadOnlyList<int>)new[] { 1, 24, 4 })
            },
            lines,
            preferredOutputName: "preferred");

        PaddleCtcOutputCandidate value = Assert.IsType<PaddleCtcOutputCandidate>(selected);
        Assert.Equal("preferred", value.OutputName);
    }

    [Fact]
    public void OutputSelectorFailsClosedWhenDictionaryDoesNotMatch()
    {
        PaddleCtcOutputCandidate? selected = PaddleCtcOutputSelector.Select(
            new[]
            {
                ("output", (IReadOnlyList<int>)new[] { 1, 24, 100 })
            },
            new[] { "A", "B" });

        Assert.Null(selected);
    }

    [Fact]
    public void PlateNormalizerKeepsOnlyAsciiLettersAndDigits()
    {
        Assert.Equal(
            "BQE469",
            PaddleOnnxPlateReader.NormalizePlateText(" bqé-469 京 "));
    }

    [Fact]
    public void PaddleDictionaryLoaderPreservesTokenOrderAndDropsFinalNewline()
    {
        string path = TestTempRoot.NewPath("paddle-dict", ".txt");
        try
        {
            File.WriteAllText(path, "A\r\nB\r\n-\r\n");

            string[] dictionary = PaddleDictionaryLoader.Load(path);

            Assert.Equal(new[] { "A", "B", "-" }, dictionary);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void PaddleDictionaryLoaderRejectsEmptyDictionary()
    {
        string path = TestTempRoot.NewPath("paddle-dict", ".txt");
        try
        {
            File.WriteAllText(path, "   \r\n");

            Assert.Throws<InvalidDataException>(() =>
                PaddleDictionaryLoader.Load(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void CtcDecodeCanEmitAppendedSpaceToken()
    {
        string[] dictionary = { "A", " " };
        float[] probabilities =
        {
            0.05f, 0.90f, 0.05f,
            0.05f, 0.05f, 0.90f
        };

        (string text, double confidence) = PaddleCtcDecoder.Decode(
            probabilities,
            2,
            3,
            dictionary);

        Assert.Equal("A ", text);
        Assert.InRange(confidence, 0.89, 0.91);
    }

}
