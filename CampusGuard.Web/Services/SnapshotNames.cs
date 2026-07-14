namespace CampusGuard.Web.Services;

/// <summary>
/// Camera-name sanitizer for unknown-face snapshot files. MUST stay
/// byte-identical to CameraWorker.Sanitize in the VisionWorker - the
/// worker writes "unknown_{Sanitize(camera)}_{timestamp}.jpg" and the
/// dashboard matches those files back to cameras by this same prefix.
/// </summary>
public static class SnapshotNames
{
    public static string Sanitize(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();

        var chars = value
            .Select(c => invalid.Contains(c) || c == ' ' ? '-' : c)
            .ToArray();

        string result = new string(chars).Trim('-');

        return result.Length == 0 ? "camera" : result;
    }
}
