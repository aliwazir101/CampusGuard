using CampusGuard.VisionWorker.Configuration;
using CampusGuard.VisionWorker.Pipeline;
using Microsoft.Extensions.Configuration;

namespace CampusGuard.Tests;

/// <summary>PERF-1 knob validation: FaceDetectionMaxSidePx / CameraFaceDetectionMaxSidePx(ById).</summary>
public sealed class FaceDetectionSizePolicyTests
{
    [Fact]
    public void Defaults_AreFullResolutionEverywhere_WithoutWarnings()
    {
        var policy = FaceDetectionSizePolicy.From(0, null);

        Assert.Equal(0, policy.GlobalMaxSidePx);
        Assert.Empty(policy.CameraMaxSidePx);
        Assert.Empty(policy.Warnings);
        Assert.Equal(0, policy.ResolveMaxSidePx("Office"));
        Assert.Contains("full resolution", policy.Describe());
    }

    [Fact]
    public void PerCameraEntryOverridesGlobal_CaseInsensitively()
    {
        var policy = FaceDetectionSizePolicy.From(1280, new Dictionary<string, int>
        {
            ["Office"] = 960,
            ["Gate"] = 0,
        });

        Assert.Empty(policy.Warnings);
        Assert.Equal(960, policy.ResolveMaxSidePx("office"));
        Assert.Equal(960, policy.ResolveMaxSidePx(" OFFICE "));
        Assert.Equal(0, policy.ResolveMaxSidePx("gate"));
        Assert.Equal(1280, policy.ResolveMaxSidePx("USB Camera"));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(-1280)]
    [InlineData(1)]
    [InlineData(319)]
    public void InvalidGlobal_FallsBackToFullResolution_WithOneWarning(int value)
    {
        var policy = FaceDetectionSizePolicy.From(value, null);

        Assert.Equal(0, policy.GlobalMaxSidePx);
        var warning = Assert.Single(policy.Warnings);
        Assert.Contains("FaceDetectionMaxSidePx", warning);
        Assert.Contains(value.ToString(), warning);
    }

    [Theory]
    [InlineData(-5)]
    [InlineData(100)]
    [InlineData(319)]
    public void InvalidPerCameraValue_FallsBackToGlobal_WithOneWarning(int value)
    {
        var policy = FaceDetectionSizePolicy.From(1280, new Dictionary<string, int> { ["Office"] = value });

        Assert.Equal(1280, policy.ResolveMaxSidePx("Office"));
        Assert.Empty(policy.CameraMaxSidePx);
        var warning = Assert.Single(policy.Warnings);
        Assert.Contains("CameraFaceDetectionMaxSidePx['Office']", warning);
        Assert.Contains("1280", warning);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(320)]
    [InlineData(640)]
    [InlineData(100000)] // larger than any frame: resolved to full resolution per frame, not a config error
    public void ValidValues_AreAccepted(int value)
    {
        Assert.True(FaceDetectionSizePolicy.IsValid(value));
        var policy = FaceDetectionSizePolicy.From(value, new Dictionary<string, int> { ["Gate"] = value });
        Assert.Empty(policy.Warnings);
        Assert.Equal(value, policy.ResolveMaxSidePx("Gate"));
        Assert.Equal(value, policy.ResolveMaxSidePx("Other"));
    }

    [Fact]
    public void UnmatchedCameraKeys_ReportsEntriesThatNameNoLoadedCamera()
    {
        var policy = FaceDetectionSizePolicy.From(0, new Dictionary<string, int>
        {
            ["Office"] = 1280,
            ["Main Gate"] = 960,
            ["Old Lobby Name"] = 640,
        });

        var unmatched = policy.UnmatchedCameraKeys(new[] { "office", "Main Gate", "USB Camera" });

        Assert.Equal(new[] { "Old Lobby Name" }, unmatched);
        Assert.Empty(policy.UnmatchedCameraKeys(new[] { "Office", "Main Gate", "Old Lobby Name" }));
    }

    [Fact]
    public void BlankKey_IsIgnoredWithWarning()
    {
        var policy = FaceDetectionSizePolicy.From(0, new Dictionary<string, int> { ["  "] = 640, ["Office"] = 640 });

        Assert.Single(policy.CameraMaxSidePx);
        Assert.Single(policy.Warnings);
        Assert.Equal(640, policy.ResolveMaxSidePx("Office"));
    }

    [Fact]
    public void Describe_ListsGlobalAndOverrides()
    {
        var policy = FaceDetectionSizePolicy.From(0, new Dictionary<string, int> { ["Office"] = 1280, ["Gate"] = 0 });

        string text = policy.Describe();

        Assert.Contains("global 0 (full resolution)", text);
        Assert.Contains("Gate=0 (full)", text);
        Assert.Contains("Office=1280 px", text);
    }

    // ---- OPS-2 (D20): by camera Id first --------------------------------------

    [Fact]
    public void IdEntryWinsOverNameEntryAndGlobal()
    {
        var policy = FaceDetectionSizePolicy.From(1280,
            new Dictionary<string, int> { ["Main Gate"] = 960 },
            new Dictionary<string, int> { ["1"] = 640, ["2"] = 0 });

        Assert.Empty(policy.Warnings);
        Assert.Equal(640, policy.ResolveMaxSidePx(1, "Main Gate"));
        Assert.Equal(0, policy.ResolveMaxSidePx(2, "ANPR [Group: Hostels]"));
        Assert.Equal(960, policy.ResolveMaxSidePx(3, "main gate"));   // no Id entry: the name entry
        Assert.Equal(960, policy.ResolveMaxSidePx(0, "Main Gate"));   // Id unknown: the name entry
        Assert.Equal(1280, policy.ResolveMaxSidePx(3, "Other"));
        Assert.Equal(1280, policy.ResolveMaxSidePx(0, null));
        Assert.Equal(new Dictionary<int, int> { [1] = 640, [2] = 0 }, policy.CameraMaxSidePxById);
    }

    [Fact]
    public void IdKeysAreWholeNumbersAboveZero_OthersAreIgnoredWithAWarning()
    {
        var policy = FaceDetectionSizePolicy.From(1280, null, new Dictionary<string, int>
        {
            [" 2 "] = 640,
            ["02"] = 960,
            ["Main Gate"] = 640,
            ["-3"] = 640,
            ["3.0"] = 640,
            ["0"] = 640,
            [""] = 640,
        });

        Assert.Equal(640, policy.ResolveMaxSidePx(2, null));
        Assert.Single(policy.CameraMaxSidePxById);
        Assert.Equal(6, policy.Warnings.Count);
        Assert.Contains(policy.Warnings, w => w.Contains("CameraFaceDetectionMaxSidePxById has camera Id 2 twice ('02')"));
        foreach (string bad in new[] { "Main Gate", "-3", "3.0", "0", "" })
            Assert.Contains(policy.Warnings, w => w.Contains($"has the key '{bad}', which is not a camera Id"));
    }

    [Theory]
    [InlineData(-5)]
    [InlineData(100)]
    [InlineData(319)]
    public void InvalidIdValue_IsSkipped_SoTheNameEntryOrGlobalApplies(int value)
    {
        var policy = FaceDetectionSizePolicy.From(1280,
            new Dictionary<string, int> { ["Main Gate"] = 960 },
            new Dictionary<string, int> { ["1"] = value, ["2"] = value });

        Assert.Empty(policy.CameraMaxSidePxById);
        Assert.Equal(960, policy.ResolveMaxSidePx(1, "Main Gate"));
        Assert.Equal(1280, policy.ResolveMaxSidePx(2, "ANPR"));
        Assert.Equal(2, policy.Warnings.Count);
        Assert.Contains($"CameraFaceDetectionMaxSidePxById['1']={value} is invalid", policy.Warnings[0]);
    }

    [Fact]
    public void NameEntries_StillApply_WithOneDeprecationNoteEach()
    {
        var policy = FaceDetectionSizePolicy.From(0, new Dictionary<string, int> { ["Office"] = 1280, ["Gate"] = 0, [" "] = 640 });

        Assert.Single(policy.Warnings);                 // the blank key, as before
        Assert.Equal(2, policy.Deprecations.Count);     // the blank key gets no note
        Assert.Contains(policy.Deprecations, n => n.StartsWith(
            "RecognitionSettings:CameraFaceDetectionMaxSidePx['Office'] is keyed by camera name, which is deprecated", StringComparison.Ordinal));
        Assert.All(policy.Deprecations, n => Assert.Contains("RecognitionSettings:CameraFaceDetectionMaxSidePxById", n));
        Assert.Equal(1280, policy.ResolveMaxSidePx(5, "Office"));
        Assert.Empty(FaceDetectionSizePolicy.From(1280, null, new Dictionary<string, int> { ["1"] = 640 }).Deprecations);
    }

    [Fact]
    public void UnmatchedCameraIds_ReportsIdEntriesNoLoadedCameraHas()
    {
        var policy = FaceDetectionSizePolicy.From(0, null, new Dictionary<string, int> { ["1"] = 1280, ["7"] = 960 });

        Assert.Equal(new[] { 7 }, policy.UnmatchedCameraIds(new[] { 1, 2 }));
        Assert.Empty(policy.UnmatchedCameraIds(new[] { 1, 2, 7 }));
    }

    [Fact]
    public void Describe_ListsIdEntriesBeforeDeprecatedNameEntries()
    {
        var policy = FaceDetectionSizePolicy.From(1280,
            new Dictionary<string, int> { ["Office"] = 960 },
            new Dictionary<string, int> { ["2"] = 0, ["1"] = 640 });

        Assert.Equal("global 1280 px; per camera Id: 1=640 px, 2=0 (full); per camera name (deprecated): Office=960 px",
            policy.Describe());
    }

    [Fact]
    public void IdEntries_BindFromWorkerJson()
    {
        const string json = "{ \"RecognitionSettings\": { \"FaceDetectionMaxSidePx\": 1280, " +
                            "\"CameraFaceDetectionMaxSidePxById\": { \"1\": 960, \"2\": 0 } } }";
        var configuration = new ConfigurationBuilder()
            .AddJsonStream(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json)))
            .Build();
        var settings = new RecognitionSettings();
        configuration.GetSection("RecognitionSettings").Bind(settings);

        var policy = FaceDetectionSizePolicy.From(settings.FaceDetectionMaxSidePx, settings.CameraFaceDetectionMaxSidePx,
            settings.CameraFaceDetectionMaxSidePxById);

        Assert.Empty(policy.Warnings);
        Assert.Equal(960, policy.ResolveMaxSidePx(1, "Main Gate [Group: Gates | Bldg: Main]"));
        Assert.Equal(0, policy.ResolveMaxSidePx(2, "ANPR [Group: Hostels]"));
        Assert.Equal(1280, policy.ResolveMaxSidePx(3, "USB Camera"));
    }

    [Fact]
    public void CameraWorker_StampsTheCameraId_AndLooksUpCapsAndPlateSearchAreasByIt()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null && !File.Exists(Path.Combine(current.FullName, "CampusGuard.slnx")))
            current = current.Parent;
        Assert.NotNull(current);
        string source = File.ReadAllText(Path.Combine(current!.FullName,
            "CampusGuard.VisionWorker", "HostedServices", "CameraWorker.cs"));

        // The producer stamps every live frame; detection, the per-camera start line and the plate path use it.
        Assert.Matches(@"captureEpoch,\s*CameraId: cam\.Id\)", source);
        Assert.Contains("_faceDetectionSizes.ResolveMaxSidePx(task.CameraId, task.CameraName)", source);
        Assert.Contains("_faceDetectionSizes.ResolveMaxSidePx(camera.Id, camera.Name)", source);
        Assert.Matches(@"AnprCameraRoiResolver\.Resolve\(\s*task\.CameraId,\s*task\.CameraName,\s*_recognition\.AnprCameraRoiById,\s*_recognition\.AnprCameraRoi\)", source);
        Assert.DoesNotContain("ResolveMaxSidePx(task.CameraName)", source);
        Assert.Contains("_recognition.CameraFaceDetectionMaxSidePxById", source);
    }
}
