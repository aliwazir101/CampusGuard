namespace CampusGuard.VisionWorker.Evaluation;

/// <summary>
/// Deletes a folder an evaluation run created inside its own work folder,
/// retrying a few times when Windows still holds a freshly copied file (a
/// scanner or the indexer opening it gives a sharing violation for a moment).
/// Only a folder strictly inside the given run root is ever deleted: the root
/// itself and everything outside it are refused before anything is touched.
/// After the last attempt the error is thrown, as before.
/// </summary>
public static class EvalScratchDelete
{
    public const int DefaultAttempts = 5;
    public static readonly TimeSpan DefaultWait = TimeSpan.FromMilliseconds(250);

    public static void DeleteFolder(string runRoot, string folder, Action<string>? log = null,
        int attempts = DefaultAttempts, TimeSpan? wait = null)
    {
        if (string.IsNullOrWhiteSpace(runRoot)) throw new ArgumentException("The run's root folder is required.", nameof(runRoot));
        if (string.IsNullOrWhiteSpace(folder)) throw new ArgumentException("The folder is required.", nameof(folder));
        if (attempts < 1) throw new ArgumentOutOfRangeException(nameof(attempts), "At least one attempt.");
        string root = Normalize(runRoot);
        string target = Normalize(folder);
        if (!target.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Refusing to delete {target}: only folders inside the run's folder {root} are deleted.");

        TimeSpan pause = wait ?? DefaultWait;
        for (int attempt = 1; ; attempt++)
        {
            if (!Directory.Exists(target)) return;
            try
            {
                Directory.Delete(target, recursive: true);
                return;
            }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && attempt < attempts)
            {
                // No path in the message: enrollment folders carry subject codes.
                log?.Invoke($"A run folder could not be deleted yet ({ex.GetType().Name}); attempt {attempt} of {attempts}, " +
                            $"retrying in {(int)pause.TotalMilliseconds} ms.");
                Thread.Sleep(pause);
            }
        }
    }

    private static string Normalize(string path) =>
        Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
}
