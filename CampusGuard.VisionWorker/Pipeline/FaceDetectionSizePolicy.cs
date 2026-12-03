namespace CampusGuard.VisionWorker.Pipeline;

/// <summary>
/// PERF-1: validated view of RecognitionSettings.FaceDetectionMaxSidePx and
/// CameraFaceDetectionMaxSidePx. Built once at worker start; pure and
/// unit-tested. 0 means "detect at native resolution" (legacy behaviour).
/// A value below <see cref="MinimumMaxSidePx"/> other than 0 is invalid:
/// the global falls back to 0 and a per-camera entry falls back to the
/// global, each with one warning. Camera keys match the camera NAME
/// case-insensitively.
/// </summary>
public sealed class FaceDetectionSizePolicy
{
    public const int MinimumMaxSidePx = 320;

    private readonly Dictionary<string, int> _perCamera;

    private FaceDetectionSizePolicy(int globalMaxSidePx, Dictionary<string, int> perCamera, List<string> warnings)
    {
        GlobalMaxSidePx = globalMaxSidePx;
        _perCamera = perCamera;
        Warnings = warnings;
    }

    public int GlobalMaxSidePx { get; }

    /// <summary>Validated per-camera entries (camera name -> max side).</summary>
    public IReadOnlyDictionary<string, int> CameraMaxSidePx => _perCamera;

    /// <summary>Startup warnings produced while validating the configuration.</summary>
    public IReadOnlyList<string> Warnings { get; }

    public static bool IsValid(int maxSidePx) => maxSidePx == 0 || maxSidePx >= MinimumMaxSidePx;

    public static FaceDetectionSizePolicy From(int globalMaxSidePx, IReadOnlyDictionary<string, int>? perCamera)
    {
        var warnings = new List<string>();

        int global = globalMaxSidePx;
        if (!IsValid(global))
        {
            warnings.Add(
                $"RecognitionSettings:FaceDetectionMaxSidePx={global} is invalid (use 0 for full resolution or {MinimumMaxSidePx}+); detecting at full resolution.");
            global = 0;
        }

        var validated = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (perCamera != null)
        {
            foreach (var (key, value) in perCamera)
            {
                if (string.IsNullOrWhiteSpace(key))
                {
                    warnings.Add("RecognitionSettings:CameraFaceDetectionMaxSidePx has an empty camera name; entry ignored.");
                    continue;
                }

                if (!IsValid(value))
                {
                    warnings.Add(
                        $"RecognitionSettings:CameraFaceDetectionMaxSidePx['{key}']={value} is invalid (use 0 for full resolution or {MinimumMaxSidePx}+); using the global value {global}.");
                    continue;
                }

                if (!validated.TryAdd(key.Trim(), value))
                    warnings.Add($"RecognitionSettings:CameraFaceDetectionMaxSidePx has duplicate camera name '{key}' (names match case-insensitively); first entry kept.");
            }
        }

        return new FaceDetectionSizePolicy(global, validated, warnings);
    }

    /// <summary>The cap for one camera: its own entry when present, else the global value.</summary>
    public int ResolveMaxSidePx(string cameraName) =>
        cameraName != null && _perCamera.TryGetValue(cameraName.Trim(), out int value) ? value : GlobalMaxSidePx;

    /// <summary>
    /// Per-camera keys that match none of the loaded camera names: typically a
    /// camera renamed on the dashboard after the config was written.
    /// </summary>
    public IReadOnlyList<string> UnmatchedCameraKeys(IEnumerable<string> loadedCameraNames)
    {
        var loaded = new HashSet<string>(
            loadedCameraNames.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()),
            StringComparer.OrdinalIgnoreCase);
        return _perCamera.Keys.Where(k => !loaded.Contains(k)).OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public string Describe()
    {
        string global = GlobalMaxSidePx == 0 ? "0 (full resolution)" : GlobalMaxSidePx + " px";
        if (_perCamera.Count == 0)
            return $"global {global}; no per-camera overrides";
        string overrides = string.Join(", ",
            _perCamera.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase)
                .Select(p => $"{p.Key}={(p.Value == 0 ? "0 (full)" : p.Value + " px")}"));
        return $"global {global}; per camera: {overrides}";
    }
}
