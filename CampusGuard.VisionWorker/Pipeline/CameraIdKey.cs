using System.Globalization;

namespace CampusGuard.VisionWorker.Pipeline;

/// <summary>
/// OPS-2 (D20): the key of a per-camera setting keyed by camera Id
/// (Cameras.Id, the "Camera #" on the Cameras page). Camera names contain ':',
/// the configuration separator, and change on a rename; the Id does neither.
/// </summary>
public static class CameraIdKey
{
    /// <summary>A whole number above 0 and nothing else (no sign, decimals or inner spaces).</summary>
    public static bool TryParse(string? key, out int cameraId)
    {
        cameraId = 0;
        return !string.IsNullOrWhiteSpace(key) &&
               int.TryParse(key.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out cameraId) &&
               cameraId > 0;
    }

    /// <summary>The warning for a key that is not a camera Id.</summary>
    public static string NotAnId(string setting, string key) =>
        $"{setting} has the key '{key}', which is not a camera Id (a whole number above 0, the \"Camera #\" on the Cameras page); entry ignored.";
}
