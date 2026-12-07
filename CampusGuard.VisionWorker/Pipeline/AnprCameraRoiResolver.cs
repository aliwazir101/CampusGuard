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
/// decorations. OPS-2: the camera's Id entry (AnprCameraRoiById) wins, also a
/// disabled one; then the deprecated name rules: exact names win; "Gate" also
/// matches a runtime label such as "Gate [Group: Main Gates | ...]"; "*" is an
/// optional final fallback. Nothing is configured by default.
/// </summary>
public static class AnprCameraRoiResolver
{
    private const string ByIdSetting = "RecognitionSettings:AnprCameraRoiById";
    private const string ByNameSetting = "RecognitionSettings:AnprCameraRoi";

    public static ResolvedAnprCameraRoi? Resolve(
        int cameraId,
        string? cameraName,
        IReadOnlyDictionary<string, AnprRoiRegion>? byId,
        IReadOnlyDictionary<string, AnprRoiRegion>? byName)
    {
        if (cameraId > 0 && byId != null)
        {
            // First matching key wins ("2" before "02"), as Check reports.
            foreach (KeyValuePair<string, AnprRoiRegion> pair in byId)
            {
                if (CameraIdKey.TryParse(pair.Key, out int id) && id == cameraId)
                    return pair.Value == null || !pair.Value.Enabled
                        ? null
                        : new ResolvedAnprCameraRoi($"Id {id}", pair.Value);
            }
        }

        return Resolve(cameraName, byName);
    }

    /// <summary>
    /// Startup check: warnings for Id keys that are not camera Ids or repeat an
    /// Id, and one deprecation note per name key.
    /// </summary>
    public static (IReadOnlyList<string> Warnings, IReadOnlyList<string> Deprecations) Check(
        IReadOnlyDictionary<string, AnprRoiRegion>? byId,
        IReadOnlyDictionary<string, AnprRoiRegion>? byName)
    {
        var warnings = new List<string>();
        var deprecations = new List<string>();
        var seen = new HashSet<int>();
        foreach (string key in byId?.Keys ?? Enumerable.Empty<string>())
        {
            if (!CameraIdKey.TryParse(key, out int id))
                warnings.Add(CameraIdKey.NotAnId(ByIdSetting, key));
            else if (!seen.Add(id))
                warnings.Add($"{ByIdSetting} has camera Id {id} twice ('{key}'); the first entry is used.");
        }

        foreach (string key in byName?.Keys ?? Enumerable.Empty<string>())
        {
            if (string.IsNullOrWhiteSpace(key))
                continue;
            deprecations.Add(
                $"{ByNameSetting}['{key.Trim()}'] is keyed by camera name, which is deprecated (a rename on the Cameras page drops it): " +
                $"move it to {ByIdSetting} under the camera's Id (\"Camera #\" on the Cameras page). An Id entry wins over a name entry.");
        }

        return (warnings, deprecations);
    }

    /// <summary>Id keys that match none of the loaded cameras (deleted, or a typo).</summary>
    public static IReadOnlyList<int> UnmatchedIds(
        IReadOnlyDictionary<string, AnprRoiRegion>? byId,
        IEnumerable<int> loadedCameraIds)
    {
        var loaded = loadedCameraIds.ToHashSet();
        return (byId?.Keys ?? Enumerable.Empty<string>())
            .Select(key => CameraIdKey.TryParse(key, out int id) ? id : 0)
            .Where(id => id > 0 && !loaded.Contains(id))
            .Distinct()
            .OrderBy(id => id)
            .ToList();
    }

    /// <summary>Name rules only (deprecated keys; callers without a camera Id).</summary>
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
