using CampusGuard.Core.Application.Unknowns;

namespace CampusGuard.Tests;

public sealed class UnknownEvidenceFilesTests
{
    [Fact]
    public void FaceCropName_MapsToFullFrameName()
    {
        string? result = UnknownEvidenceFiles.GetFullFrameFileName(
            "unknown_Office_20260723_153507_123.jpg");

        Assert.Equal(
            "unknown_full_Office_20260723_153507_123.jpg",
            result);
    }

    [Fact]
    public void DirectoryInput_IsReducedToSafeFileName()
    {
        string? result = UnknownEvidenceFiles.GetFullFrameFileName(
            @"C:\unsafe\unknown_Camera_20260723_153507_123.jpg");

        Assert.Equal(
            "unknown_full_Camera_20260723_153507_123.jpg",
            result);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("match_Camera_20260723.jpg")]
    [InlineData("unknown_full_Camera_20260723.jpg")]
    public void UnsupportedName_ReturnsNull(string? fileName)
    {
        Assert.Null(UnknownEvidenceFiles.GetFullFrameFileName(fileName));
    }
}
