using System.Security.Cryptography;

namespace CampusGuard.Core.Application.Persons;

/// <summary>
/// Computes a stable SHA-256 fingerprint for the same primary enrollment
/// image served by /enrollment-photo/{personId}. This detects exact stored
/// photo reuse without changing identity records or requiring AI models.
/// </summary>
public sealed record EnrollmentPhotoFingerprint(
    int PersonId,
    string FileName,
    string Sha256,
    long SizeBytes);

public static class EnrollmentPhotoFingerprinting
{
    private static readonly string[] SupportedExtensions =
    {
        ".jpg",
        ".jpeg",
        ".png",
        ".bmp"
    };

    public static EnrollmentPhotoFingerprint? TryCreate(
        string enrollRoot,
        int personId,
        string displayName)
    {
        if (personId <= 0 || string.IsNullOrWhiteSpace(enrollRoot))
            return null;

        string? directory =
            EnrollmentFolderIdentity.FindDirectory(enrollRoot, personId) ??
            EnrollmentFolderIdentity.FindLegacyDirectory(enrollRoot, displayName);

        if (directory is null)
            return null;

        string? primaryPhoto = Directory
            .GetFiles(directory)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(IsSupportedImage);

        if (primaryPhoto is null || !File.Exists(primaryPhoto))
            return null;

        using var stream = new FileStream(
            primaryPhoto,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);

        using SHA256 sha256 = SHA256.Create();
        string fingerprint = Convert.ToHexString(
            sha256.ComputeHash(stream));

        return new EnrollmentPhotoFingerprint(
            personId,
            Path.GetFileName(primaryPhoto),
            fingerprint,
            stream.Length);
    }

    private static bool IsSupportedImage(string path)
    {
        string extension = Path.GetExtension(path);

        return SupportedExtensions.Contains(
            extension,
            StringComparer.OrdinalIgnoreCase);
    }
}
