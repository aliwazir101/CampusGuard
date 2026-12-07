namespace CampusGuard.VisionWorker.Evaluation;

/// <summary>
/// REC-1 R3 (Annex B section 3): the dataset and every output stay inside the
/// evaluation root (default D:\CampusGuardData\Eval). Refused anywhere in the
/// repository, %TEMP%, D:\CampusGuardRuntime, D:\CampusGuardDevelopment (the
/// live data) or the configured live data folder. The command line has no
/// bypass; tests use the internal constructor with a root under TestTempRoot.
/// </summary>
public sealed class EvalPathGuard
{
    public const string DefaultRoot = @"D:\CampusGuardData\Eval";

    private static readonly string[] FixedRefusals =
    {
        @"D:\CampusGuardRuntime",
        @"D:\CampusGuardDevelopment",
        @"D:\CGTmp"
    };

    private readonly List<string> _refused = new();

    public string Root { get; }

    public EvalPathGuard(string? root, string? liveDataFolder = null)
        : this(string.IsNullOrWhiteSpace(root) ? DefaultRoot : root, liveDataFolder, allowTemp: false)
    {
    }

    internal EvalPathGuard(string root, string? liveDataFolder, bool allowTemp)
    {
        Root = Normalize(root);
        _refused.AddRange(FixedRefusals.Select(Normalize));
        if (!allowTemp)
        {
            _refused.Add(Normalize(Path.GetTempPath()));
            string? temp = Environment.GetEnvironmentVariable("TEMP");
            if (!string.IsNullOrWhiteSpace(temp)) _refused.Add(Normalize(temp));
        }
        if (!string.IsNullOrWhiteSpace(liveDataFolder))
            _refused.Add(Normalize(liveDataFolder));
    }

    /// <summary>True when the path is inside the root and in no refused place.</summary>
    public bool IsAllowed(string path, out string reason)
    {
        reason = "";
        string full;
        try { full = Normalize(path); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            reason = "The path is not valid.";
            return false;
        }

        if (!IsInside(full, Root))
        {
            reason = $"The path must be inside the evaluation root {Root}.";
            return false;
        }

        foreach (string refused in _refused.Where(r => r.Length > 0))
        {
            if (IsInside(full, refused) || IsInside(Root, refused))
            {
                reason = "The path is in a protected place (live data, runtime, development data or %TEMP%).";
                return false;
            }
        }

        if (FindRepository(full) is not null || FindRepository(Root) is not null)
        {
            reason = "The path is inside a CampusGuard repository.";
            return false;
        }

        return true;
    }

    private static string? FindRepository(string path)
    {
        for (var dir = new DirectoryInfo(path); dir != null; dir = dir.Parent)
        {
            if (!dir.Exists) continue;
            if (File.Exists(Path.Combine(dir.FullName, "CampusGuard.slnx")) ||
                Directory.Exists(Path.Combine(dir.FullName, ".git")) ||
                File.Exists(Path.Combine(dir.FullName, ".git")))
                return dir.FullName;
        }

        return null;
    }

    private static bool IsInside(string path, string folder) =>
        string.Equals(path, folder, StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private static string Normalize(string path) =>
        Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
}
