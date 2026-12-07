namespace CampusGuard.VisionWorker.Pipeline;

/// <summary>
/// PERF-1: validated view of RecognitionSettings.FaceDetectionMaxSidePx,
/// CameraFaceDetectionMaxSidePxById and CameraFaceDetectionMaxSidePx. Built
/// once at worker start; pure and unit-tested. 0 means "detect at native
/// resolution" (legacy behaviour). A value below <see cref="MinimumMaxSidePx"/>
/// other than 0 is invalid: the global falls back to 0 and a per-camera entry
/// is skipped (the next rule applies), each with one warning.
/// OPS-2 (D20): a camera's cap is looked up by its Id first (Cameras.Id, the
/// "Camera #" on the Cameras page; survives a rename, and names with ':' cannot
/// be written as configuration keys), then by its NAME (case-insensitive,
/// deprecated: one note per key at start), then the global value.
/// </summary>
public sealed class FaceDetectionSizePolicy
{
    public const int MinimumMaxSidePx = 320;

    private const string ByIdSetting = "RecognitionSettings:CameraFaceDetectionMaxSidePxById";
    private const string ByNameSetting = "RecognitionSettings:CameraFaceDetectionMaxSidePx";

    private readonly Dictionary<string, int> _perCamera;
    private readonly Dictionary<int, int> _perCameraId;

    private FaceDetectionSizePolicy(int globalMaxSidePx, Dictionary<int, int> perCameraId, Dictionary<string, int> perCamera,
        List<string> warnings, List<string> deprecations)
    {
        GlobalMaxSidePx = globalMaxSidePx;
        _perCameraId = perCameraId;
        _perCamera = perCamera;
        Warnings = warnings;
        Deprecations = deprecations;
    }

    public int GlobalMaxSidePx { get; }

    /// <summary>Validated per-camera entries by camera Id (Id -> max side).</summary>
    public IReadOnlyDictionary<int, int> CameraMaxSidePxById => _perCameraId;

    /// <summary>Validated per-camera entries by camera name (name -> max side), deprecated.</summary>
    public IReadOnlyDictionary<string, int> CameraMaxSidePx => _perCamera;

    /// <summary>Startup warnings produced while validating the configuration.</summary>
    public IReadOnlyList<string> Warnings { get; }

    /// <summary>One note per name-keyed entry: use the Id form instead.</summary>
    public IReadOnlyList<string> Deprecations { get; }

    public static bool IsValid(int maxSidePx) => maxSidePx == 0 || maxSidePx >= MinimumMaxSidePx;

    public static FaceDetectionSizePolicy From(int globalMaxSidePx, IReadOnlyDictionary<string, int>? perCamera,
        IReadOnlyDictionary<string, int>? perCameraId = null)
    {
        var warnings = new List<string>();
        var deprecations = new List<string>();

        int global = globalMaxSidePx;
        if (!IsValid(global))
        {
            warnings.Add(
                $"RecognitionSettings:FaceDetectionMaxSidePx={global} is invalid (use 0 for full resolution or {MinimumMaxSidePx}+); detecting at full resolution.");
            global = 0;
        }

        var byId = new Dictionary<int, int>();
        if (perCameraId != null)
        {
            foreach (var (key, value) in perCameraId)
            {
                if (!CameraIdKey.TryParse(key, out int id))
                {
                    warnings.Add(CameraIdKey.NotAnId(ByIdSetting, key));
                    continue;
                }

                if (!IsValid(value))
                {
                    warnings.Add(
                        $"{ByIdSetting}['{key}']={value} is invalid (use 0 for full resolution or {MinimumMaxSidePx}+); camera {id} uses its name entry or the global value {global}.");
                    continue;
                }

                if (!byId.TryAdd(id, value))
                    warnings.Add($"{ByIdSetting} has camera Id {id} twice ('{key}'); first entry kept.");
            }
        }

        var validated = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (perCamera != null)
        {
            foreach (var (key, value) in perCamera)
            {
                if (string.IsNullOrWhiteSpace(key))
                {
                    warnings.Add($"{ByNameSetting} has an empty camera name; entry ignored.");
                    continue;
                }

                if (!IsValid(value))
                {
                    warnings.Add(
                        $"{ByNameSetting}['{key}']={value} is invalid (use 0 for full resolution or {MinimumMaxSidePx}+); using the global value {global}.");
                    continue;
                }

                if (!validated.TryAdd(key.Trim(), value))
                {
                    warnings.Add($"{ByNameSetting} has duplicate camera name '{key}' (names match case-insensitively); first entry kept.");
                    continue;
                }

                deprecations.Add(
                    $"{ByNameSetting}['{key.Trim()}'] is keyed by camera name, which is deprecated (a rename on the Cameras page drops it): " +
                    $"move it to {ByIdSetting} under the camera's Id (\"Camera #\" on the Cameras page). An Id entry wins over a name entry.");
            }
        }

        return new FaceDetectionSizePolicy(global, byId, validated, warnings, deprecations);
    }

    /// <summary>The cap for one camera: its Id entry, else its name entry, else the global value.</summary>
    public int ResolveMaxSidePx(int cameraId, string? cameraName)
    {
        if (cameraId > 0 && _perCameraId.TryGetValue(cameraId, out int byId))
            return byId;
        return cameraName != null && _perCamera.TryGetValue(cameraName.Trim(), out int byName) ? byName : GlobalMaxSidePx;
    }

    /// <summary>Name-only lookup (callers without a camera Id, such as offline evaluation).</summary>
    public int ResolveMaxSidePx(string cameraName) => ResolveMaxSidePx(0, cameraName);

    /// <summary>
    /// Per-camera name keys that match none of the loaded camera names: typically a
    /// camera renamed on the dashboard after the config was written.
    /// </summary>
    public IReadOnlyList<string> UnmatchedCameraKeys(IEnumerable<string> loadedCameraNames)
    {
        var loaded = new HashSet<string>(
            loadedCameraNames.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()),
            StringComparer.OrdinalIgnoreCase);
        return _perCamera.Keys.Where(k => !loaded.Contains(k)).OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Per-camera Id keys that match none of the loaded cameras (deleted, or a typo).</summary>
    public IReadOnlyList<int> UnmatchedCameraIds(IEnumerable<int> loadedCameraIds)
    {
        var loaded = loadedCameraIds.ToHashSet();
        return _perCameraId.Keys.Where(id => !loaded.Contains(id)).OrderBy(id => id).ToList();
    }

    public string Describe()
    {
        string global = GlobalMaxSidePx == 0 ? "0 (full resolution)" : GlobalMaxSidePx + " px";
        if (_perCamera.Count == 0 && _perCameraId.Count == 0)
            return $"global {global}; no per-camera overrides";

        var parts = new List<string> { $"global {global}" };
        if (_perCameraId.Count > 0)
            parts.Add("per camera Id: " + string.Join(", ",
                _perCameraId.OrderBy(p => p.Key).Select(p => $"{p.Key}={Format(p.Value)}")));
        if (_perCamera.Count > 0)
            parts.Add("per camera name (deprecated): " + string.Join(", ",
                _perCamera.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase).Select(p => $"{p.Key}={Format(p.Value)}")));
        return string.Join("; ", parts);
    }

    private static string Format(int value) => value == 0 ? "0 (full)" : value + " px";
}
