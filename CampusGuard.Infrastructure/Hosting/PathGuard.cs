using CampusGuard.Infrastructure.Common;
using Microsoft.Extensions.Configuration;

namespace CampusGuard.Infrastructure.Hosting;

/// <summary>
/// TRIAL-1: an opt-in fence for a self-contained installation (the trial kit).
/// With <c>PathGuard:Root</c> set, a host refuses to start when a path it would
/// read or write resolves outside that folder:
/// <list type="bullet">
/// <item>the configured paths, after environment variables and the PortablePath
/// drive fallback (a missing drive maps to ProgramData, which is outside);</item>
/// <item>the folders derived from the database path (the Logs folder beside the
/// Data folder, the Web's Enroll folder);</item>
/// <item>the <c>CAMPUSGUARD_LOG_DIR</c> override.</item>
/// </list>
/// A relative path, a junction or symbolic link between the root and a path, and
/// Postgres (its data lives outside the folder) are refused too. Paths are compared
/// in full, case-insensitively, against the root plus a trailing separator, so a
/// sibling such as "&lt;root&gt;2" does not pass. Without the setting nothing is
/// checked: the KUST pilot is unchanged.
/// </summary>
public static class PathGuard
{
    public const string RootSetting = "PathGuard:Root";
    public const string LogDirectoryVariable = "CAMPUSGUARD_LOG_DIR";

    public enum HostKind
    {
        Web,
        Worker
    }

    // Must be set when the guard is on: the host would otherwise fall back to a
    // default (a path relative to the release folder, or none at all).
    private static readonly string[] RequiredForBoth =
    {
        "RecognitionSettings:DatabasePath",
        "DataProtection:KeyRingPath"
    };

    private static readonly string[] RequiredForWorker = { "RecognitionSettings:EnrollPath" };

    private static readonly string[] RequiredForWeb =
    {
        "Dashboard:DatabasePath",
        "AuthSecurity:InitialAdminPasswordFolder"
    };

    // Checked when set.
    private static readonly string[] Optional =
    {
        "RecognitionSettings:EnrollPath",
        "Dashboard:SnapshotsPath",
        "EventHub:SharedKeyFile",
        "BroadcastSettings:EventHubKeyFile",
        "AlertSettings:Email:PasswordFile",
        "Evaluation:Root"
    };

    /// <summary>
    /// The reasons to refuse the start; empty when the guard is off or every path is
    /// inside the root. Messages name settings and paths, never values of secrets.
    /// </summary>
    public static IReadOnlyList<string> Check(
        IConfiguration configuration,
        HostKind host,
        Func<string, string?>? environment = null)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        environment ??= Environment.GetEnvironmentVariable;

        string? configuredRoot = configuration[RootSetting];
        if (string.IsNullOrWhiteSpace(configuredRoot))
            return Array.Empty<string>();

        var problems = new List<string>();
        string expandedRoot = Environment.ExpandEnvironmentVariables(configuredRoot.Trim());
        if (!Path.IsPathFullyQualified(expandedRoot))
        {
            problems.Add($"{RootSetting} must be an absolute folder path (found '{configuredRoot}').");
            return problems;
        }

        string root = Normalize(expandedRoot);
        string? driveRoot = Path.GetPathRoot(root);
        if (driveRoot is null || string.Equals(Normalize(driveRoot), root, StringComparison.OrdinalIgnoreCase))
        {
            problems.Add($"{RootSetting} must be a folder, not a drive root (found '{root}').");
            return problems;
        }

        if (!Directory.Exists(root))
        {
            problems.Add($"{RootSetting} folder does not exist: {root}.");
            return problems;
        }

        if (IsReparsePoint(root, out string? rootError))
        {
            problems.Add(rootError ?? $"{RootSetting} {root} is a junction or symbolic link.");
            return problems;
        }

        var guard = new Context(root, problems);

        IEnumerable<string> required = RequiredForBoth.Concat(host == HostKind.Worker ? RequiredForWorker : RequiredForWeb);
        foreach (string setting in required)
        {
            string? value = configuration[setting];
            if (string.IsNullOrWhiteSpace(value))
                problems.Add($"{setting} must be set when {RootSetting} is on.");
        }

        var resolved = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string setting in RequiredForBoth.Concat(RequiredForWorker).Concat(RequiredForWeb).Concat(Optional).Distinct())
        {
            string? value = configuration[setting];
            if (string.IsNullOrWhiteSpace(value))
                continue;
            if (guard.CheckConfigured(setting, value) is { } full)
                resolved[setting] = full;
        }

        // Folders the hosts derive from the database path: Logs beside the Data
        // folder (both hosts, DiagnosticLogPath), Enroll beside it (the Web).
        foreach (string setting in new[] { "RecognitionSettings:DatabasePath", "Dashboard:DatabasePath" })
        {
            if (!resolved.TryGetValue(setting, out string? database))
                continue;

            string? dataRoot = Path.GetDirectoryName(Path.GetDirectoryName(database) ?? "");
            if (string.IsNullOrEmpty(dataRoot))
            {
                problems.Add($"{setting} ({database}) needs a Data folder inside a data folder (Logs and Enroll sit beside Data).");
                continue;
            }

            guard.CheckDerived($"the Logs folder beside {setting}", Path.Combine(dataRoot, "Logs"));
            if (host == HostKind.Web && setting == "Dashboard:DatabasePath")
                guard.CheckDerived($"the Enroll folder beside {setting}", Path.Combine(dataRoot, "Enroll"));
        }

        string? logOverride = environment(LogDirectoryVariable);
        if (!string.IsNullOrWhiteSpace(logOverride))
            guard.CheckConfigured($"the {LogDirectoryVariable} environment variable", logOverride);

        if (string.Equals(configuration["UsePostgres"], "true", StringComparison.OrdinalIgnoreCase))
            problems.Add($"UsePostgres must be false when {RootSetting} is on (the Postgres data lives outside the folder).");

        return problems;
    }

    /// <summary>True when <paramref name="path"/> is strictly inside <paramref name="root"/> (both full paths).</summary>
    public static bool IsInside(string path, string root)
    {
        string p = Normalize(path) + Path.DirectorySeparatorChar;
        string r = Normalize(root) + Path.DirectorySeparatorChar;
        return p.Length > r.Length && p.StartsWith(r, StringComparison.OrdinalIgnoreCase);
    }

    private static string Normalize(string path) =>
        Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    private static bool IsReparsePoint(string path, out string? error)
    {
        error = null;
        try
        {
            if (!File.Exists(path) && !Directory.Exists(path))
                return false;
            return File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = $"{path} could not be checked for junctions or symbolic links ({ex.GetType().Name}).";
            return true;
        }
    }

    private sealed class Context(string root, List<string> problems)
    {
        /// <summary>A configured value: expanded, PortablePath-resolved, absolute, inside the root.</summary>
        public string? CheckConfigured(string label, string value)
        {
            string resolved = PortablePath.Resolve(value.Trim());
            if (!Path.IsPathFullyQualified(resolved))
            {
                problems.Add($"{label} must be an absolute path (found '{value}').");
                return null;
            }

            return CheckDerived(label, resolved);
        }

        public string? CheckDerived(string label, string path)
        {
            string full = Normalize(path);
            if (!IsInside(full, root))
            {
                problems.Add($"{label} resolves to {full}, outside {RootSetting} {root}.");
                return null;
            }

            // A junction or symbolic link between the root and the path could lead outside.
            for (string? current = full;
                 current is not null && IsInside(current, root);
                 current = Path.GetDirectoryName(current))
            {
                if (IsReparsePoint(current, out string? error))
                {
                    problems.Add(error ?? $"{label}: {current} is a junction or symbolic link.");
                    return null;
                }
            }

            return full;
        }
    }
}
