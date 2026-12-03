using CampusGuard.Core.Application.Persons;

namespace CampusGuard.Tests;

public sealed class EnrollmentPhotoFingerprintingTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "CampusGuardPhotoFingerprintTests",
        Guid.NewGuid().ToString("N"));

    [Fact]
    public void ExactSamePrimaryPhoto_ProducesSameFingerprint()
    {
        byte[] photo = { 1, 2, 3, 4, 5, 6 };
        WritePhoto(1, "First", "a.jpg", photo);
        WritePhoto(2, "Second", "a.jpg", photo);

        EnrollmentPhotoFingerprint? first =
            EnrollmentPhotoFingerprinting.TryCreate(_root, 1, "First");
        EnrollmentPhotoFingerprint? second =
            EnrollmentPhotoFingerprinting.TryCreate(_root, 2, "Second");

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Equal(first!.Sha256, second!.Sha256);
        Assert.Equal(photo.Length, first.SizeBytes);
    }

    [Fact]
    public void DifferentPrimaryPhoto_ProducesDifferentFingerprint()
    {
        WritePhoto(1, "First", "a.jpg", new byte[] { 1, 2, 3 });
        WritePhoto(2, "Second", "a.jpg", new byte[] { 1, 2, 4 });

        EnrollmentPhotoFingerprint? first =
            EnrollmentPhotoFingerprinting.TryCreate(_root, 1, "First");
        EnrollmentPhotoFingerprint? second =
            EnrollmentPhotoFingerprinting.TryCreate(_root, 2, "Second");

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.NotEqual(first!.Sha256, second!.Sha256);
    }

    [Fact]
    public void PrimaryPhoto_UsesSameStableOrderingAsPhotoEndpoint()
    {
        WritePhoto(1, "First", "z.jpg", new byte[] { 9 });
        WritePhoto(1, "First", "a.png", new byte[] { 1 });

        EnrollmentPhotoFingerprint? result =
            EnrollmentPhotoFingerprinting.TryCreate(_root, 1, "First");

        Assert.NotNull(result);
        Assert.Equal("a.png", result!.FileName);
    }

    [Fact]
    public void MissingOrUnsupportedPhoto_ReturnsNull()
    {
        string directory = Path.Combine(
            _root,
            EnrollmentFolderIdentity.Build(1, "First", "Normal"));
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "readme.txt"), "not an image");

        Assert.Null(EnrollmentPhotoFingerprinting.TryCreate(
            _root,
            1,
            "First"));
    }

    private void WritePhoto(
        int personId,
        string name,
        string fileName,
        byte[] content)
    {
        string directory = Path.Combine(
            _root,
            EnrollmentFolderIdentity.Build(personId, name, "Normal"));
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, fileName), content);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }
}
