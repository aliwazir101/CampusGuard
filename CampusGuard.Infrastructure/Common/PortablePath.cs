using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace CampusGuard.Infrastructure.Common;

/// <summary>
/// Makes configured paths machine-portable, so ONE appsettings.json works
/// on every deployment without manual edits:
///
///  1. Environment variables are expanded ("%ProgramData%\CampusGuard\..."
///     is a valid setting).
///  2. If a rooted path points at a drive that does not exist on THIS
///     machine (e.g. appsettings says D:\CampusGuardData but the server
///     only has C:), it falls back automatically to
///     %ProgramData%\CampusGuard\&lt;tail&gt; and logs one clear warning.
///     The dev machine (where D: exists) is completely unaffected.
///
/// Born from a real deployment: the server had no D: drive, the database
/// silently failed to initialize, and the dashboard's "Add Camera" saved
/// into the void. Never again.
/// </summary>
public static class PortablePath
{
    private static readonly ConcurrentDictionary<string, string> Cache = new();

    public static string Resolve(string configured, ILogger? logger = null)
    {
        if (string.IsNullOrWhiteSpace(configured))
            return configured;

        return Cache.GetOrAdd(configured, c => ResolveCore(c, logger));
    }

    private static string ResolveCore(string configured, ILogger? logger)
    {
        string path = Environment.ExpandEnvironmentVariables(configured);

        // Relative paths keep their existing semantics (callers combine
        // them with AppContext.BaseDirectory themselves).
        if (!Path.IsPathRooted(path))
            return path;

        string? root = Path.GetPathRoot(path);
        if (string.IsNullOrEmpty(root) || Directory.Exists(root))
            return path; // drive exists on this machine - use as configured

        // Drive missing here: map the tail under ProgramData\CampusGuard.
        // "D:\CampusGuardData\Data\facerec.db" -> "...\CampusGuard\Data\facerec.db"
        string tail = path.Substring(root.Length);
        var parts = tail.Split(
            new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
            StringSplitOptions.RemoveEmptyEntries);

        int idx = Array.FindIndex(parts,
            s => s.Equals("CampusGuardData", StringComparison.OrdinalIgnoreCase));
        string relative = string.Join(
            Path.DirectorySeparatorChar.ToString(),
            idx >= 0 ? parts[(idx + 1)..] : parts);

        string fallback = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "CampusGuard",
            relative);

        logger?.LogWarning(
            "Configured path {Configured} points at a drive that does not exist " +
            "on this machine - using {Fallback} instead (one appsettings, every machine).",
            configured, fallback);

        return fallback;
    }
}
