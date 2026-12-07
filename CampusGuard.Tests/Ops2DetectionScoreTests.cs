using System.Text.Json;
using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Infrastructure;
using CampusGuard.Infrastructure.AI;
using CampusGuard.VisionWorker.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenCvSharp;

namespace CampusGuard.Tests;

/// <summary>
/// OPS-2 commit 8 (D19 and the owner's addendum): one face-detection score.
/// RecognitionSettings:MinDetectionScore is YuNet's own score threshold (it was
/// hard-coded 0.8) and the Worker's quality gate; 0.8 in the code default and
/// in every shipped Worker config, so detection is unchanged; outside 0.5 to
/// 0.99 a warning and 0.8. The production worker.json also carries
/// MaxCvThreads 2 (owner decision; measured again on the deployment PC).
/// </summary>
public sealed class Ops2DetectionScoreTests
{
    // ---- One value everywhere ----------------------------------------------------

    [Fact]
    public void CodeDefaults_AllAreTheOneScore()
    {
        Assert.Equal(0.8, FaceDetectionThreshold.Default);
        Assert.Equal(FaceDetectionThreshold.Default, new RecognitionSettings().MinDetectionScore);
        Assert.Equal((float)FaceDetectionThreshold.Default, OpenCvFaceDetector.DefaultScoreThreshold);
        Assert.Equal(OpenCvFaceDetector.DefaultScoreThreshold, new OpenCvFaceDetector("unused.onnx").ScoreThreshold);
    }

    [Theory]
    [InlineData("CampusGuard.VisionWorker/appsettings.json")]
    [InlineData("deploy/config/production/worker.json")]
    public void ShippedWorkerConfigs_SetTheOneScore(string relative)
    {
        using var config = Json(relative.Split('/'));

        double score = config.RootElement.GetProperty("RecognitionSettings").GetProperty("MinDetectionScore").GetDouble();

        Assert.Equal(FaceDetectionThreshold.Default, score);
    }

    [Fact]
    public void NoWebConfig_SetsAnotherScore()
    {
        string root = RepoRoot();
        var webConfigs = Directory.GetFiles(Path.Combine(root, "CampusGuard.Web"), "appsettings*.json")
            .Append(Path.Combine(root, "deploy", "config", "production", "web.json"))
            .ToList();
        Assert.True(webConfigs.Count >= 2);

        foreach (string path in webConfigs)
        {
            using var config = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (config.RootElement.TryGetProperty("RecognitionSettings", out var section) &&
                section.TryGetProperty("MinDetectionScore", out var score))
                Assert.True(score.GetDouble() == FaceDetectionThreshold.Default, $"{path} sets MinDetectionScore {score}");
        }
    }

    [Fact]
    public void ProductionWorkerJson_SetsMaxCvThreadsTwo_TheReleaseDefaultStaysEight()
    {
        using var config = Json("deploy", "config", "production", "worker.json");

        Assert.Equal(2, config.RootElement.GetProperty("CameraSettings").GetProperty("MaxCvThreads").GetInt32());
        // The release's own default stays 8 (the console, a scratch run, evaluation).
        using var appsettings = Json("CampusGuard.VisionWorker", "appsettings.json");
        Assert.Equal(8, appsettings.RootElement.GetProperty("CameraSettings").GetProperty("MaxCvThreads").GetInt32());
    }

    // ---- Validation ------------------------------------------------------------

    [Theory]
    [InlineData(0.8)]
    [InlineData(0.5)]
    [InlineData(0.99)]
    [InlineData(0.85)]
    public void ValuesFromHalfTo099_AreUsedAsTheyAre(double configured)
    {
        var threshold = FaceDetectionThreshold.From(configured);

        Assert.Equal(configured, threshold.Value);
        Assert.Null(threshold.Warning);
    }

    [Theory]
    [InlineData(0.49)]
    [InlineData(0.0)]
    [InlineData(-0.8)]
    [InlineData(0.995)]
    [InlineData(1.0)]
    [InlineData(80.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void ValuesOutsideHalfTo099_GiveAWarningAndTheDefault(double configured)
    {
        var threshold = FaceDetectionThreshold.From(configured);

        Assert.Equal(FaceDetectionThreshold.Default, threshold.Value);
        Assert.NotNull(threshold.Warning);
        Assert.StartsWith("RecognitionSettings:MinDetectionScore=", threshold.Warning);
        Assert.Contains("use 0.8", threshold.Warning);
    }

    [Theory]
    [InlineData(null, 0.8, false)]
    [InlineData("", 0.8, false)]
    [InlineData("0.85", 0.85, false)]
    [InlineData("0.3", 0.8, true)]
    [InlineData("0,85", 0.8, true)]   // a comma is not a decimal point here
    [InlineData("high", 0.8, true)]
    public void FromConfiguration_ReadsTheWorkerKey(string? text, double expected, bool warns)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [FaceDetectionThreshold.SettingKey] = text })
            .Build();

        var threshold = FaceDetectionThreshold.FromConfiguration(configuration);

        Assert.Equal(expected, threshold.Value);
        Assert.Equal(warns, threshold.Warning is not null);
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(-0.5f)]
    [InlineData(1.01f)]
    [InlineData(float.NaN)]
    public void Detector_RefusesAThresholdOutsideZeroToOne(float threshold)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new OpenCvFaceDetector("unused.onnx", threshold));
    }

    // ---- The detector really uses it --------------------------------------------

    [Theory]
    [InlineData(null, 0.8f)]
    [InlineData("0.85", 0.85f)]
    [InlineData("0.2", 0.8f)]
    public void InfrastructureDi_GivesTheDetectorTheConfiguredScore(string? configured, float expected)
    {
        var values = new Dictionary<string, string?>
        {
            ["UseMockAI"] = "false",
            ["UseMockDatabase"] = "true",
            ["UseMockHardware"] = "true",
            [FaceDetectionThreshold.SettingKey] = configured,
        };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddInfrastructureServices(configuration);
        using var provider = services.BuildServiceProvider();

        var detector = Assert.IsType<OpenCvFaceDetector>(provider.GetRequiredService<IFaceDetector>());

        Assert.Equal(expected, detector.ScoreThreshold);
        Assert.Equal(OpenCvFaceDetector.DefaultModelPath, typeof(OpenCvFaceDetector)
            .GetField("_modelPath", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(detector));
    }

    [Fact]
    public void RealModel_KeepsOnlyFacesAtOrAboveItsThreshold()
    {
        // A drawn face (no photo): YuNet scores it low. With a low threshold it comes
        // back with that low score; with 0.8 (production) it does not. This proves the
        // threshold reaches the native detector instead of a constant.
        string model = Path.Combine(AppContext.BaseDirectory, "AI", "yunet.onnx");
        using var frame = DrawnFace();
        using var low = new OpenCvFaceDetector(model, 0.05f);
        using var production = new OpenCvFaceDetector(model, 0.8f);

        CoreFaceDetection[] lowFaces = low.Detect(frame, 0);
        CoreFaceDetection[] productionFaces = production.Detect(frame, 0);

        Assert.NotEmpty(lowFaces);
        Assert.All(lowFaces, f => Assert.True(f.Score >= 0.05f, $"score {f.Score}"));
        Assert.Contains(lowFaces, f => f.Score < 0.8f);
        Assert.All(productionFaces, f => Assert.True(f.Score >= 0.8f, $"score {f.Score}"));
        Assert.True(productionFaces.Length < lowFaces.Length);
    }

    private static Mat DrawnFace()
    {
        var mat = new Mat(480, 640, MatType.CV_8UC3, new Scalar(200, 200, 200));
        var skin = new Scalar(140, 170, 220);
        Cv2.Ellipse(mat, new Point(320, 240), new Size(90, 120), 0, 0, 360, skin, -1);
        Cv2.Circle(mat, new Point(285, 210), 12, Scalar.White, -1);
        Cv2.Circle(mat, new Point(355, 210), 12, Scalar.White, -1);
        Cv2.Circle(mat, new Point(285, 210), 6, new Scalar(40, 30, 20), -1);
        Cv2.Circle(mat, new Point(355, 210), 6, new Scalar(40, 30, 20), -1);
        Cv2.Line(mat, new Point(320, 225), new Point(312, 265), new Scalar(110, 130, 180), 3);
        Cv2.Ellipse(mat, new Point(320, 295), new Size(35, 12), 0, 0, 180, new Scalar(60, 60, 150), 4);
        Cv2.Ellipse(mat, new Point(320, 150), new Size(95, 45), 0, 180, 360, new Scalar(30, 40, 60), -1);
        return mat;
    }

    private static JsonDocument Json(params string[] relative) =>
        JsonDocument.Parse(File.ReadAllText(Path.Combine(new[] { RepoRoot() }.Concat(relative).ToArray())));

    private static string RepoRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null && !File.Exists(Path.Combine(current.FullName, "CampusGuard.slnx")))
            current = current.Parent;
        Assert.NotNull(current);
        return current!.FullName;
    }
}
