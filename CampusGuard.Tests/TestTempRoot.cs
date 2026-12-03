using Microsoft.Data.Sqlite;

namespace CampusGuard.Tests;

/// <summary>
/// HOUSE-1: the ONE place tests create temporary files and folders.
///
/// Every test path lives under <c>%TEMP%\CampusGuardTests\&lt;run id&gt;\</c>. Fixtures
/// delete their own folder on dispose; anything a failing test leaves behind
/// goes with the whole run root when the test process exits, and run roots
/// older than a day (a crashed or killed run) are removed when the next run
/// starts. Before HOUSE-1 the shared P2 fixture kept every folder by design and
/// SQLite tests left their -wal/-shm files, so each full run leaked ~650
/// folders into %TEMP% - and into the profile root whenever TEMP/TMP were
/// unset, because .NET then falls back to %USERPROFILE%.
///
/// The guard test <c>TestTempRootTests.NoTestCreatesTemporaryPathsOutsideTheRunRoot</c>
/// fails if any other test file calls the system temp APIs directly.
/// </summary>
public static class TestTempRoot
{
    public const string FolderName = "CampusGuardTests";
    public static readonly TimeSpan StaleAfter = TimeSpan.FromDays(1);

    private static readonly Lazy<string> Run = new(CreateRunRoot, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>%TEMP%\CampusGuardTests (never the bare profile folder).</summary>
    public static string BaseDirectory => Path.Combine(TempBase(), FolderName);

    /// <summary>This test process's private root.</summary>
    public static string RunRoot => Run.Value;

    /// <summary>Creates and returns a new empty folder under the run root.</summary>
    public static string NewDirectory(string prefix)
    {
        string path = NewPath(prefix);
        Directory.CreateDirectory(path);
        return path;
    }

    /// <summary>A unique, not-yet-existing path under the run root (e.g. for a .db file).</summary>
    public static string NewPath(string prefix, string extension = "") =>
        Path.Combine(RunRoot, $"{Sanitize(prefix)}-{Guid.NewGuid():N}{extension}");

    /// <summary>
    /// Best-effort delete of a test file or folder under the run root, never
    /// throwing. Files also lose their SQLite -wal/-shm/-journal sidecars;
    /// SQLite pools are cleared first because a pooled connection keeps the
    /// database file open after the owning object is disposed. With
    /// <paramref name="includeSiblings"/>, entries next to <paramref name="path"/>
    /// whose names start with its name (e.g. "&lt;root&gt;-missing-B") go too.
    /// Paths outside the run root are refused.
    /// </summary>
    public static bool TryDelete(string? path, bool includeSiblings = false)
    {
        if (string.IsNullOrWhiteSpace(path) || !IsUnderRunRoot(path))
            return false;

        var targets = new List<string> { Path.GetFullPath(path) };
        if (includeSiblings)
        {
            string parent = Path.GetDirectoryName(targets[0])!;
            string name = Path.GetFileName(targets[0]);
            if (Directory.Exists(parent))
            {
                targets.AddRange(Directory.EnumerateFileSystemEntries(parent, name + "*")
                    .Where(p => !string.Equals(p, targets[0], StringComparison.OrdinalIgnoreCase)));
            }
        }

        bool allGone = true;
        foreach (string target in targets)
            allGone &= DeleteWithRetries(target);
        return allGone;
    }

    /// <summary>
    /// Deletes run roots under <paramref name="baseDirectory"/> created more than
    /// <paramref name="maxAge"/> before <paramref name="utcNow"/>, except
    /// <paramref name="keepName"/>. Returns how many were removed.
    /// </summary>
    public static int CleanupStaleRuns(string baseDirectory, DateTime utcNow, TimeSpan maxAge, string? keepName = null)
    {
        if (!Directory.Exists(baseDirectory))
            return 0;

        int removed = 0;
        foreach (string run in Directory.EnumerateDirectories(baseDirectory))
        {
            if (keepName != null && string.Equals(Path.GetFileName(run), keepName, StringComparison.OrdinalIgnoreCase))
                continue;
            if (utcNow - Directory.GetCreationTimeUtc(run) <= maxAge)
                continue;
            try
            {
                Directory.Delete(run, recursive: true);
                removed++;
            }
            catch
            {
                // Still locked (another run, antivirus): try again next time.
            }
        }
        return removed;
    }

    private static string CreateRunRoot()
    {
        string baseDirectory = BaseDirectory;
        Directory.CreateDirectory(baseDirectory);
        CleanupStaleRuns(baseDirectory, DateTime.UtcNow, StaleAfter);

        string run = Path.Combine(baseDirectory,
            $"{DateTime.UtcNow:yyyyMMddTHHmmss}-{Environment.ProcessId}-{Guid.NewGuid().ToString("N")[..8]}");
        Directory.CreateDirectory(run);
        AppDomain.CurrentDomain.ProcessExit += (_, _) => DeleteWithRetries(run);
        return run;
    }

    private static string TempBase()
    {
        string temp = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar);
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd(Path.DirectorySeparatorChar);
        // With TEMP and TMP unset, Windows reports the profile root as the temp
        // folder. Never litter it: use the per-user temp folder it should have been.
        if (OperatingSystem.IsWindows() && string.Equals(temp, profile, StringComparison.OrdinalIgnoreCase))
            temp = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Temp");
        return temp;
    }

    private static bool IsUnderRunRoot(string path)
    {
        string full = Path.GetFullPath(path);
        string root = Path.GetFullPath(RunRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return full.StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }

    private static bool DeleteWithRetries(string target)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                if (Directory.Exists(target))
                    Directory.Delete(target, recursive: true);
                foreach (string file in new[] { target, target + "-wal", target + "-shm", target + "-journal" })
                {
                    if (File.Exists(file))
                        File.Delete(file);
                }
                return true;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }

            // A pooled SQLite connection (or a just-closed native handle) can
            // hold the file briefly after its owner was disposed.
            SqliteConnection.ClearAllPools();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            Thread.Sleep(50 * (attempt + 1));
        }
        return false;
    }

    private static string Sanitize(string prefix)
    {
        var invalid = Path.GetInvalidFileNameChars();
        string clean = new(prefix.Select(c => invalid.Contains(c) ? '-' : c).ToArray());
        return string.IsNullOrWhiteSpace(clean) ? "test" : clean;
    }
}
