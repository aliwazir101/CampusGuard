using CampusGuard.Infrastructure.AI.Anpr;
using CampusGuard.VisionWorker.Configuration;

namespace CampusGuard.VisionWorker.Pipeline;

public sealed record ResolvedAnprCameraRoi(
    string MatchKey,
    AnprRoiRegion Region)
{
    public PlateDetectionRoi ToDetectionRoi()
    {
        float? threshold = Region.DetectorConfidenceThreshold > 0
            ? (float)Region.DetectorConfidenceThreshold
            : null;

        return new PlateDetectionRoi(
            Enabled: Region.Enabled,
            X: Region.X,
            Y: Region.Y,
            Width: Region.W,
            Height: Region.H,
            Zoom: Region.Zoom,
            ConfidenceThreshold: threshold);
    }
}

/// <summary>
/// Resolves a camera-specific ANPR ROI without coupling it to database display
/// decorations. Exact names win; "Office" also matches a runtime label such as
/// "Office [Group: Main Gates | ...]"; "*" is an optional final fallback.
/// </summary>
public static class AnprCameraRoiResolver
{
    public static ResolvedAnprCameraRoi? Resolve(
        string? cameraName,
        IReadOnlyDictionary<string, AnprRoiRegion>? configured)
    {
        if (string.IsNullOrWhiteSpace(cameraName) ||
            configured == null || configured.Count == 0)
            return null;

        string name = cameraName.Trim();

        if (TryFind(
                configured,
                pair => string.Equals(
                    pair.Key.Trim(),
                    name,
                    StringComparison.OrdinalIgnoreCase),
                out KeyValuePair<string, AnprRoiRegion> exact))
            return Enabled(exact);

        int decorationIndex = name.IndexOf(" [", StringComparison.Ordinal);
        string baseName = decorationIndex > 0
            ? name[..decorationIndex].Trim()
            : name;

        if (TryFind(
                configured,
                pair => string.Equals(
                    pair.Key.Trim(),
                    baseName,
                    StringComparison.OrdinalIgnoreCase),
                out KeyValuePair<string, AnprRoiRegion> baseMatch))
            return Enabled(baseMatch);

        KeyValuePair<string, AnprRoiRegion> prefixMatch = configured
            .Where(pair =>
                !string.IsNullOrWhiteSpace(pair.Key) &&
                !string.Equals(pair.Key.Trim(), "*", StringComparison.Ordinal))
            .OrderByDescending(pair => pair.Key.Trim().Length)
            .FirstOrDefault(pair => name.StartsWith(
                pair.Key.Trim() + " [",
                StringComparison.OrdinalIgnoreCase));

        if (!string.IsNullOrWhiteSpace(prefixMatch.Key))
            return Enabled(prefixMatch);

        if (TryFind(
                configured,
                pair => string.Equals(
                    pair.Key.Trim(),
                    "*",
                    StringComparison.Ordinal),
                out KeyValuePair<string, AnprRoiRegion> wildcard))
            return Enabled(wildcard);

        return null;
    }

    private static bool TryFind(
        IEnumerable<KeyValuePair<string, AnprRoiRegion>> configured,
        Func<KeyValuePair<string, AnprRoiRegion>, bool> predicate,
        out KeyValuePair<string, AnprRoiRegion> match)
    {
        foreach (KeyValuePair<string, AnprRoiRegion> pair in configured)
        {
            if (string.IsNullOrWhiteSpace(pair.Key) || !predicate(pair))
                continue;

            match = pair;
            return true;
        }

        match = default;
        return false;
    }

    private static ResolvedAnprCameraRoi? Enabled(
        KeyValuePair<string, AnprRoiRegion> pair)
    {
        if (pair.Value == null || !pair.Value.Enabled)
            return null;

        return new ResolvedAnprCameraRoi(pair.Key.Trim(), pair.Value);
    }
}
