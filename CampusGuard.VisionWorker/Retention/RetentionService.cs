using CampusGuard.VisionWorker.Configuration;
using CampusGuard.Core.Application.Incidents;
using CampusGuard.Core.Domain.Persistence;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CampusGuard.VisionWorker.Retention;

/// <summary>
/// Background sweep that prunes old evidence FILES so the data folder
/// cannot grow unbounded: face/plate snapshots (unknown_*, match_*,
/// plate_*.jpg) and clips (*.mp4). Folder resolution mirrors
/// CameraWorker/ClipService exactly: [database folder]\unknown, \plates,
/// \clips. The Enroll folder lives OUTSIDE this tree and is never touched.
/// Database rows are never deleted here (audit-history policy belongs to
/// the institution). Fail-soft: any error is logged and skipped - a
/// retention hiccup must never affect recognition.
/// </summary>
public sealed class RetentionService : BackgroundService
{
    private static readonly TimeSpan StartupDelay = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan MinFileAge = TimeSpan.FromMinutes(10);

    private readonly ILogger<RetentionService> _logger;
    private readonly RetentionSettings _settings;
    private readonly string _snapshotDir;
    private readonly string _plateCropDir;
    private readonly string _clipsDir;
    private readonly IFaceDatabase _database;

    public RetentionService(
        ILogger<RetentionService> logger,
        IOptions<RecognitionSettings> recognition,
        IOptions<RetentionSettings> settings,
        IFaceDatabase database)
    {
        _logger = logger;
        _settings = settings.Value;
        _database = database;

        // Same resolution as CameraWorker: relative DatabasePath anchors
        // to the binary folder, evidence dirs are siblings of the DB file.
        string dbPath = recognition.Value.DatabasePath;
        if (!Path.IsPathRooted(dbPath))
            dbPath = Path.Combine(AppContext.BaseDirectory, dbPath);

        string baseDir = Path.GetDirectoryName(dbPath) ?? AppContext.BaseDirectory;
        _snapshotDir = Path.Combine(baseDir, "unknown");
        _plateCropDir = Path.Combine(baseDir, "plates");
        _clipsDir = Path.Combine(baseDir, "clips");
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_settings.Enabled)
        {
            _logger.LogInformation(
                "Retention is DISABLED (Retention:Enabled=false) - evidence files will accumulate indefinitely.");
            return;
        }

        int sweepHours = Math.Max(1, _settings.SweepIntervalHours);
        _logger.LogInformation(
            "Retention active: snapshots {SnapshotDays}d, clips {ClipDays}d, sweep every {Hours}h. " +
            "Folders: {Snapshots} | {Plates} | {Clips}",
            _settings.SnapshotRetentionDays, _settings.ClipRetentionDays, sweepHours,
            _snapshotDir, _plateCropDir, _clipsDir);

        try
        {
            // Let cameras connect and the first events land before churning
            // the disk.
            await Task.Delay(StartupDelay, stoppingToken);

            while (!stoppingToken.IsCancellationRequested)
            {
                RunSweep();
                await Task.Delay(TimeSpan.FromHours(sweepHours), stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
    }

    private void RunSweep()
    {
        int snapshotDays = Math.Max(1, _settings.SnapshotRetentionDays);
        int clipDays = Math.Max(1, _settings.ClipRetentionDays);

        HashSet<string> holds;
        try
        {
            if (!_database.IsAvailable)
            {
                _logger.LogWarning("Retention sweep skipped: evidence-hold database is unavailable (fail-safe, no files deleted).");
                return;
            }
            holds = _database.GetActiveIncidentEvidenceHolds()
                .Where(e => IncidentEvidenceStatuses.IsActive(e.Status))
                .Select(e => HoldKey(e.StorageArea, e.FileName))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Retention sweep skipped: active evidence holds could not be loaded (fail-safe, no files deleted).");
            return;
        }

        var (snapCount, snapBytes) = Prune(
            _snapshotDir, new[] { "unknown_*.jpg", "match_*.jpg" }, snapshotDays, IncidentEvidenceStorage.Snapshots, holds);
        var (plateCount, plateBytes) = Prune(
            _plateCropDir, new[] { "plate_*.jpg" }, snapshotDays, IncidentEvidenceStorage.Plates, holds);
        var (clipCount, clipBytes) = Prune(
            _clipsDir, new[] { "*.mp4" }, clipDays, IncidentEvidenceStorage.Clips, holds);

        int total = snapCount + plateCount + clipCount;
        if (total > 0)
        {
            _logger.LogInformation(
                "Retention sweep: deleted {Snapshots} snapshots ({SnapMb:F1} MB), " +
                "{Plates} plate crops ({PlateMb:F1} MB), {Clips} clips ({ClipMb:F1} MB).",
                snapCount, snapBytes / 1048576.0,
                plateCount, plateBytes / 1048576.0,
                clipCount, clipBytes / 1048576.0);
        }
        else
        {
            _logger.LogDebug("Retention sweep: nothing old enough to delete.");
        }
    }

    private (int Count, long Bytes) Prune(
        string directory, string[] patterns, int retentionDays,
        string storageArea, HashSet<string> holds)
    {
        int count = 0;
        long bytes = 0;

        try
        {
            if (!Directory.Exists(directory))
                return (0, 0);

            DateTime cutoffUtc = DateTime.UtcNow.AddDays(-retentionDays);
            DateTime minAgeUtc = DateTime.UtcNow - MinFileAge;

            foreach (string pattern in patterns)
            {
                foreach (string file in Directory.EnumerateFiles(
                    directory, pattern, SearchOption.TopDirectoryOnly))
                {
                    try
                    {
                        var info = new FileInfo(file);

                        // Age by last write; the MinFileAge guard also
                        // protects any file still being assembled
                        // (clip transcodes) regardless of clock skew.
                        if (info.LastWriteTimeUtc >= cutoffUtc ||
                            info.LastWriteTimeUtc > minAgeUtc)
                        {
                            continue;
                        }

                        if (holds.Contains(HoldKey(storageArea, info.Name)))
                        {
                            _logger.LogDebug("Retention: preserved held incident evidence {File}.", info.Name);
                            continue;
                        }

                        long size = info.Length;
                        info.Delete();
                        count++;
                        bytes += size;
                    }
                    catch (Exception ex)
                    {
                        // Locked/in-use file: skip, next sweep retries.
                        _logger.LogDebug(ex, "Retention: could not delete {File}.", file);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Retention sweep failed for {Directory}.", directory);
        }

        return (count, bytes);
    }

    private static string HoldKey(string storageArea, string fileName) =>
        $"{storageArea}:{Path.GetFileName(fileName)}";
}

