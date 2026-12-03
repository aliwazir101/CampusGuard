namespace CampusGuard.Core.Application.Unknowns;

/// <summary>
/// Stable file-name relationship between an unknown-person face crop and
/// the original full camera frame saved for the same event. The database
/// continues to store the face-crop file name; the full-frame name is
/// derived without a schema migration.
/// </summary>
public static class UnknownEvidenceFiles
{
    private const string FaceCropPrefix = "unknown_";
    private const string FullFramePrefix = "unknown_full_";

    public static string? GetFullFrameFileName(string? faceCropFile)
    {
        string fileName = Path.GetFileName(faceCropFile ?? "");

        if (string.IsNullOrWhiteSpace(fileName) ||
            !fileName.StartsWith(
                FaceCropPrefix,
                StringComparison.OrdinalIgnoreCase) ||
            fileName.StartsWith(
                FullFramePrefix,
                StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return FullFramePrefix + fileName[FaceCropPrefix.Length..];
    }
}
