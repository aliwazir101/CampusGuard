using CampusGuard.VisionWorker.Pipeline;

namespace CampusGuard.Tests;

/// <summary>PERF-1 knob validation: FaceDetectionMaxSidePx / CameraFaceDetectionMaxSidePx.</summary>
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
}
