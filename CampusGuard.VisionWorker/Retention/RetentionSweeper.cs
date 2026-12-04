using System.Globalization;
using CampusGuard.Core.Application.Audit;
using CampusGuard.Core.Application.Incidents;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.VisionWorker.Configuration;
using Microsoft.Extensions.Logging;

namespace CampusGuard.VisionWorker.Retention;

/// <summary>One folder (relative to the data folder) and the file names a category owns there.</summary>
public sealed record RetentionLocation(string Folder, Func<string, bool> Matches);

/// <summary>
/// One retention category. MaxAge null = never deleted (setting 0 or less).
/// StorageArea names the incident-hold area and the database pointers the
/// sweep clears; null for files nothing in the database points at.
/// </summary>
public sealed record RetentionCategory(
    string Name,
    string Setting,
    TimeSpan? MaxAge,
    string? StorageArea,
    IReadOnlyList<RetentionLocation> Locations);

public sealed class RetentionCategoryResult
{
    public required RetentionCategory Category { get; init; }
    public int Files { get; set; }
    public long Bytes { get; set; }
    public int Held { get; set; }
    public int Failed { get; set; }
    public int RowsUpdated { get; set; }
    public bool RowsFailed { get; set; }
    public DateTime? OldestUtc { get; set; }
    public DateTime? NewestUtc { get; set; }
}

public sealed class RetentionSweepResult
{
    public bool DryRun { get; init; }
    public string? SkippedReason { get; set; }
    public List<RetentionCategoryResult> Categories { get; } = new();
    public int Files => Categories.Sum(c => c.Files);
}

/// <summary>
/// SEC-1 retention sweep (D8-D12). Per category: files older than the
/// category's age (by last write, and never younger than 10 minutes) are
/// deleted unless an active incident hold names them; holds are reloaded
/// before every category. Then the database keeps its rows and clears the
/// pointers (MarkEvidenceExpired). Dry run counts the same files and
/// deletes nothing. Every sweep writes one audit row (RetentionSweep,
/// RetentionDryRun or RetentionSweepSkipped). Fail-safe: no database or no
/// holds = nothing (more) is deleted. File names are never logged: match
/// crops carry the person's name.
/// </summary>
public sealed class RetentionSweeper
{
    public const string AuditUser = "system";
    public const string AuditTarget = "retention";
    public static readonly TimeSpan MinFileAge = TimeSpan.FromMinutes(10);

    private readonly IFaceDatabase _database;
    private readonly RetentionSettings _settings;
    private readonly string _dataDirectory;
    private readonly ILogger _logger;
    private readonly Func<DateTime> _utcNow;

    public RetentionSweeper(
        IFaceDatabase database,
        RetentionSettings settings,
        string dataDirectory,
        ILogger logger,
        Func<DateTime>? utcNow = null)
    {
        _database = database;
        _settings = settings;
        _dataDirectory = dataDirectory;
        _logger = logger;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    /// <summary>Same resolution as CameraWorker: evidence folders are siblings of the DB file.</summary>
    public static string ResolveDataDirectory(string databasePath)
    {
        string dbPath = databasePath;
        if (!Path.IsPathRooted(dbPath))
            dbPath = Path.Combine(AppContext.BaseDirectory, dbPath);
        return Path.GetDirectoryName(dbPath) ?? AppContext.BaseDirectory;
    }

    public static IReadOnlyList<RetentionCategory> Categories(RetentionSettings s) => new[]
    {
        new RetentionCategory("FaceMatch", nameof(s.FaceMatchDays), Days(s.FaceMatchDays), IncidentEvidenceStorage.Snapshots,
            new[] { new RetentionLocation("unknown", n => Is(n, "match_", ".jpg")) }),
        // unknown_* also covers the unknown_full_* frames saved with each crop.
        new RetentionCategory("UnknownFace", nameof(s.UnknownFaceDays), Days(s.UnknownFaceDays), IncidentEvidenceStorage.Snapshots,
            new[] { new RetentionLocation("unknown", n => Is(n, "unknown_", ".jpg")) }),
        new RetentionCategory("ReviewFace", nameof(s.ReviewFaceDays), Days(s.ReviewFaceDays), IncidentEvidenceStorage.Snapshots,
            new[] { new RetentionLocation("unknown", n => Is(n, "review_", ".jpg")) }),
        new RetentionCategory("PlateCrop", nameof(s.PlateCropDays), Days(s.PlateCropDays), IncidentEvidenceStorage.Plates,
            new[] { new RetentionLocation("plates", n => Is(n, "plate_", ".jpg")) }),
        new RetentionCategory("Clip", nameof(s.ClipDays), Days(s.ClipDays), IncidentEvidenceStorage.Clips,
            new[] { new RetentionLocation("clips", n => !n.StartsWith('.') && Is(n, "", ".mp4")) }),
        new RetentionCategory("AnprDiagnostics", nameof(s.AnprDiagnosticsDays), Days(s.AnprDiagnosticsDays), null,
            new[]
            {
                new RetentionLocation(Path.Combine("anpr-shadow", "crops"), n => Is(n, "crop_", ".jpg")),
                new RetentionLocation(Path.Combine("anpr-shadow", "rejected"), n => Is(n, "rejected_", ".jpg")),
                new RetentionLocation(Path.Combine("anpr-shadow", "roi"), n => Is(n, "roi_", ".jpg")),
                new RetentionLocation("anpr-shadow", n => Is(n, "shadow-", ".jsonl") || Is(n, "crop-shadow-", ".jsonl"))
            }),
        new RetentionCategory("AnprExport", nameof(s.AnprExportDays), Days(s.AnprExportDays), null,
            new[] { new RetentionLocation(Path.Combine("anpr-shadow", "exports"), n => Is(n, "", ".zip")) }),
        new RetentionCategory("Staging", nameof(s.StagingOrphanHours), Hours(s.StagingOrphanHours), null,
            new[]
            {
                new RetentionLocation("unknown", n => Is(n, ".face-", ".jpg")),
                new RetentionLocation("plates", n => Is(n, ".plate-", ".jpg")),
                new RetentionLocation("clips", n => n.StartsWith('.') && Is(n, "", ".source.mp4"))
            })
    };

    /// <summary>
    /// Writes RetentionSettingsChanged when the settings differ from the last
    /// such row (one per start at most). Returns true when a row was written.
    /// </summary>
    public static bool RecordSettingsIfChanged(IFaceDatabase database, RetentionSettings settings, ILogger logger)
    {
        try
        {
            if (!database.IsAvailable) return false;
            string summary = settings.Summary();
            var last = database.GetRecentAuditEntries(500)
                .Where(a => a.Action == AuditActions.RetentionSettingsChanged)
                .OrderByDescending(a => a.TimestampUtc).ThenByDescending(a => a.Id)
                .FirstOrDefault();
            if (last != null && string.Equals(last.Details, summary, StringComparison.Ordinal)) return false;
            database.SaveAuditEntry(new AuditEntry
            {
                Username = AuditUser, Action = AuditActions.RetentionSettingsChanged,
                Target = AuditTarget, Details = summary
            });
            return true;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Retention: the settings audit row could not be written.");
            return false;
        }
    }

    public RetentionSweepResult Run()
    {
        bool dryRun = _settings.DryRun;
        var result = new RetentionSweepResult { DryRun = dryRun };
        DateTime now = _utcNow();

        if (!IsDatabaseAvailable())
        {
            result.SkippedReason = "database unavailable";
            Report(result, now);
            return result;
        }

        foreach (var category in Categories(_settings))
        {
            if (category.MaxAge is not TimeSpan maxAge)
            {
                _logger.LogDebug("Retention {Category}: off ({Setting} <= 0, never deleted).", category.Name, category.Setting);
                continue;
            }

            HashSet<string>? holds = null;
            if (category.StorageArea != null)
            {
                holds = LoadHolds(category.StorageArea);
                if (holds == null)
                {
                    result.SkippedReason = $"active holds could not be loaded before {category.Name}";
                    break;
                }
            }

            result.Categories.Add(SweepCategory(category, maxAge, holds, now, dryRun));
        }

        Report(result, now);
        return result;
    }

    private bool IsDatabaseAvailable()
    {
        try { return _database.IsAvailable; }
        catch { return false; }
    }

    private HashSet<string>? LoadHolds(string storageArea)
    {
        try
        {
            if (!_database.IsAvailable) return null;
            return _database.GetActiveIncidentEvidenceHolds()
                .Where(e => IncidentEvidenceStatuses.IsActive(e.Status)
                    && string.Equals(e.StorageArea, storageArea, StringComparison.OrdinalIgnoreCase))
                .Select(e => Path.GetFileName(e.FileName ?? ""))
                .Where(n => n.Length > 0)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Retention: active evidence holds could not be loaded (fail-safe: nothing more is deleted in this sweep).");
            return null;
        }
    }

    private RetentionCategoryResult SweepCategory(
        RetentionCategory category, TimeSpan maxAge, HashSet<string>? holds, DateTime now, bool dryRun)
    {
        var result = new RetentionCategoryResult { Category = category };
        DateTime cutoff = now - maxAge;
        DateTime youngest = now - MinFileAge;
        if (youngest < cutoff) cutoff = youngest;
        var deleted = new List<string>();

        foreach (var location in category.Locations)
        {
            string folder = Path.Combine(_dataDirectory, location.Folder);
            try
            {
                if (!Directory.Exists(folder)) continue;
                foreach (var info in new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.TopDirectoryOnly))
                {
                    if (!location.Matches(info.Name)) continue;
                    try
                    {
                        DateTime written = info.LastWriteTimeUtc;
                        if (written >= cutoff) continue;
                        if (holds != null && holds.Contains(info.Name))
                        {
                            result.Held++;
                            continue;
                        }

                        long size = info.Length;
                        if (!dryRun)
                        {
                            info.Delete();
                            deleted.Add(info.Name);
                        }

                        result.Files++;
                        result.Bytes += size;
                        if (result.OldestUtc == null || written < result.OldestUtc) result.OldestUtc = written;
                        if (result.NewestUtc == null || written > result.NewestUtc) result.NewestUtc = written;
                    }
                    catch (Exception ex)
                    {
                        // Locked or in use: the next sweep retries. No file name here.
                        result.Failed++;
                        _logger.LogDebug("Retention {Category}: a file could not be removed ({Error}).", category.Name, ex.GetType().Name);
                    }
                }
            }
            catch (Exception ex)
            {
                result.Failed++;
                _logger.LogWarning("Retention {Category}: folder {Folder} could not be read ({Error}).", category.Name, location.Folder, ex.GetType().Name);
            }
        }

        if (!dryRun && deleted.Count > 0 && category.StorageArea != null)
        {
            try
            {
                result.RowsUpdated = _database.MarkEvidenceExpired(category.StorageArea, deleted, now);
            }
            catch (Exception ex)
            {
                result.RowsFailed = true;
                _logger.LogWarning("Retention {Category}: files were deleted but their database pointers could not be cleared ({Error}).",
                    category.Name, ex.GetType().Name);
            }
        }

        _logger.LogInformation(
            "Retention {Mode} {Category} (older than {Age}): {Files} file(s), {Megabytes:F1} MB, {Held} held, {Failed} failed, oldest {Oldest}, newest {Newest}, rows updated {Rows}.",
            dryRun ? "dry run, would delete" : "deleted", category.Name, Age(maxAge), result.Files, result.Bytes / 1048576.0,
            result.Held, result.Failed, Day(result.OldestUtc), Day(result.NewestUtc), result.RowsUpdated);
        return result;
    }

    private void Report(RetentionSweepResult result, DateTime now)
    {
        string action = result.SkippedReason != null ? AuditActions.RetentionSweepSkipped
            : result.DryRun ? AuditActions.RetentionDryRun
            : AuditActions.RetentionSweep;
        string details = Describe(result);
        if (result.SkippedReason != null)
            _logger.LogWarning("Retention sweep skipped: {Reason} (fail-safe).", result.SkippedReason);

        try
        {
            if (!_database.IsAvailable) return;
            _database.SaveAuditEntry(new AuditEntry
            {
                TimestampUtc = now, Username = AuditUser, Action = action, Target = AuditTarget, Details = details
            });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Retention: the sweep audit row could not be written.");
        }
    }

    /// <summary>Audit text: counts, sizes and dates per category, never file names.</summary>
    public static string Describe(RetentionSweepResult result)
    {
        var parts = new List<string>();
        if (result.SkippedReason != null) parts.Add("skipped: " + result.SkippedReason);
        parts.Add(result.DryRun ? "dry run, nothing deleted" : "deleted");
        foreach (var c in result.Categories)
        {
            string age = c.Category.MaxAge is TimeSpan a ? Age(a) : "off";
            if (c.Files == 0 && c.Held == 0 && c.Failed == 0)
            {
                parts.Add($"{c.Category.Name}>{age}: none");
                continue;
            }
            string text = string.Create(CultureInfo.InvariantCulture,
                $"{c.Category.Name}>{age}: {c.Files} files, {c.Bytes / 1048576.0:F1} MB, held {c.Held}");
            if (c.Files > 0) text += $", {Day(c.OldestUtc)}..{Day(c.NewestUtc)}";
            if (c.Failed > 0) text += $", failed {c.Failed}";
            if (c.RowsUpdated > 0) text += $", rows {c.RowsUpdated}";
            if (c.RowsFailed) text += ", rows NOT updated";
            parts.Add(text);
        }
        return string.Join("; ", parts);
    }

    private static TimeSpan? Days(int days) => days > 0 ? TimeSpan.FromDays(days) : null;
    private static TimeSpan? Hours(int hours) => hours > 0 ? TimeSpan.FromHours(hours) : null;

    private static bool Is(string name, string prefix, string extension) =>
        name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
        name.EndsWith(extension, StringComparison.OrdinalIgnoreCase) &&
        name.Length > prefix.Length + extension.Length;

    private static string Age(TimeSpan age) =>
        age.TotalHours % 24 == 0
            ? ((int)age.TotalDays).ToString(CultureInfo.InvariantCulture) + "d"
            : ((int)age.TotalHours).ToString(CultureInfo.InvariantCulture) + "h";

    private static string Day(DateTime? utc) =>
        utc?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "-";
}
