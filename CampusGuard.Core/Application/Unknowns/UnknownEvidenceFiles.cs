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

    /// <summary>
    /// The face-crop name a full frame was derived from (the name the
    /// database stores), or null when the name is not a full frame.
    /// </summary>
    public static string? GetFaceCropFileName(string? fullFrameFile)
    {
        string fileName = Path.GetFileName(fullFrameFile ?? "");

        if (!fileName.StartsWith(FullFramePrefix, StringComparison.OrdinalIgnoreCase) ||
            fileName.Length == FullFramePrefix.Length)
        {
            return null;
        }

        return FaceCropPrefix + fileName[FullFramePrefix.Length..];
    }
}
