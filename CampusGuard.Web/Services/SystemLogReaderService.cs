using CampusGuard.Core.Application.Diagnostics;
using CampusGuard.Infrastructure.Diagnostics;
using Microsoft.Extensions.Hosting;
using System.Text;

namespace CampusGuard.Web.Services;

public sealed class SystemLogReaderService
{
    private const int MaxFiles = 42;
    private const int MaxBytesPerFile = 4 * 1024 * 1024;
    private const int MaxParsedEntries = 6000;

    private readonly IConfiguration _configuration;
    private readonly IHostEnvironment _environment;

    public SystemLogReaderService(IConfiguration configuration, IHostEnvironment environment)
    {
        _configuration = configuration;
        _environment = environment;
    }

    public async Task<SystemLogReadResult> ReadRecentAsync(
        DateTime fromUtc,
        CancellationToken cancellationToken = default)
    {
        var errors = new List<string>();
        var files = DiscoverLogFiles(errors)
            .Where(path => File.GetLastWriteTimeUtc(path) >= fromUtc.AddDays(-1))
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .Take(MaxFiles)
            .ToList();

        var entries = new List<SystemLogEntry>();
        foreach (string path in files)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                string content = await ReadTailAsync(path, MaxBytesPerFile, cancellationToken);
                DateTime fallback = File.GetLastWriteTimeUtc(path).Date;
                entries.AddRange(SystemLogParser.Parse(content, Path.GetFileName(path), fallback));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DecoderFallbackException)
            {
                errors.Add($"{Path.GetFileName(path)}: {ex.Message}");
            }
        }

        var recent = entries
            .Where(entry => entry.TimestampUtc >= fromUtc)
            .OrderByDescending(entry => entry.TimestampUtc)
            .ThenByDescending(entry => entry.LineNumber)
            .Take(MaxParsedEntries)
            .ToList();

        return new SystemLogReadResult(
            recent,
            files
                .Select(path => Path.GetFileName(path))
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Select(name => name!)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList(),
            errors,
            DateTime.UtcNow);
    }

    private IReadOnlyList<string> DiscoverLogFiles(List<string> errors)
    {
        var directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string configuredDatabase = _configuration["RecognitionSettings:DatabasePath"] ??
                                    _configuration["Dashboard:DatabasePath"] ?? string.Empty;

        TryAddDirectory(directories, DiagnosticLogPath.ResolveSharedDirectory(configuredDatabase));
        TryAddDirectory(directories, Path.Combine(AppContext.BaseDirectory, "logs"));

        string? solutionRoot = FindSolutionRoot(_environment.ContentRootPath);
        if (!string.IsNullOrWhiteSpace(solutionRoot))
        {
            AddProjectLogDirectories(directories, Path.Combine(solutionRoot, "CampusGuard.Web"));
            AddProjectLogDirectories(directories, Path.Combine(solutionRoot, "CampusGuard.VisionWorker"));
        }

        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string directory in directories)
        {
            try
            {
                if (!Directory.Exists(directory)) continue;
                foreach (string path in Directory.EnumerateFiles(directory, "*.log", SearchOption.TopDirectoryOnly))
                {
                    string name = Path.GetFileName(path);
                    if (name.StartsWith("worker-", StringComparison.OrdinalIgnoreCase) ||
                        name.StartsWith("web-", StringComparison.OrdinalIgnoreCase))
                    {
                        files.Add(Path.GetFullPath(path));
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                errors.Add($"{Path.GetFileName(directory)}: {ex.Message}");
            }
        }

        return files.ToList();
    }

    private static void AddProjectLogDirectories(HashSet<string> directories, string projectRoot)
    {
        if (!Directory.Exists(projectRoot)) return;

        string binRoot = Path.Combine(projectRoot, "bin");
        if (!Directory.Exists(binRoot)) return;

        try
        {
            foreach (string directory in Directory.EnumerateDirectories(binRoot, "logs", SearchOption.AllDirectories))
                TryAddDirectory(directories, directory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A protected stale build folder should not hide the shared log directory.
        }
    }

    private static void TryAddDirectory(HashSet<string> directories, string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            directories.Add(Path.GetFullPath(path));
        }
        catch
        {
            // Invalid optional discovery path; shared path is still scanned.
        }
    }

    private static string? FindSolutionRoot(string startPath)
    {
        var directory = new DirectoryInfo(startPath);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "CampusGuard.slnx")))
                return directory.FullName;
            directory = directory.Parent;
        }
        return null;
    }

    private static async Task<string> ReadTailAsync(string path, int maxBytes, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 64 * 1024,
            options: FileOptions.Asynchronous | FileOptions.SequentialScan);

        long start = Math.Max(0, stream.Length - maxBytes);
        stream.Seek(start, SeekOrigin.Begin);

        using var reader = new StreamReader(
            stream,
            new UTF8Encoding(false, false),
            detectEncodingFromByteOrderMarks: true,
            bufferSize: 64 * 1024,
            leaveOpen: false);

        if (start > 0)
            _ = await reader.ReadLineAsync(cancellationToken);

        return await reader.ReadToEndAsync(cancellationToken);
    }
}
