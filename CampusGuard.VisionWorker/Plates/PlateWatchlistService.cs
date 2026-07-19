using System.Text.Json;
using System.Text.Json.Serialization;
using CampusGuard.Core.Application.Vehicles;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.VisionWorker.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CampusGuard.VisionWorker.Plates;

public sealed record PlateWatchlistEntry(
    [property: JsonPropertyName("plate")] string Plate,
    [property: JsonPropertyName("category")] string Category,
    [property: JsonPropertyName("notes")] string? Notes = null);

/// <summary>Result of a watchlist lookup, including whether it was an
/// exact or fuzzy (OCR-tolerant) match, for honest logging.</summary>
public sealed record PlateLookupResult(
    string Category,
    bool IsFuzzyMatch,
    string? MatchedPlate,
    int EditDistance);

/// <summary>
/// Vehicle watchlist, now DATABASE-backed (P2d): the Vehicles page
/// manages the PlateWatchlist table and this service polls it, so the
/// web process and the worker can never race on a shared file the way
/// the old hand-edited PlateWatchlist.json allowed. A legacy JSON file
/// is imported ONCE (then retired with an .imported-* suffix). Lookups
/// are separator/case-insensitive via PlateWatchRules.Normalize, so
/// "LEB-5700", "leb 5700" and "LEB5700" all match a camera read of
/// "LEB5700".
/// </summary>
public sealed class PlateWatchlistService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private readonly ILogger<PlateWatchlistService> _logger;
    private readonly RecognitionSettings _recognition;
    private readonly IFaceDatabase _database;
    private readonly object _sync = new();

    private Dictionary<string, PlateWatchEntry> _entries = new(StringComparer.Ordinal);
    private CancellationTokenSource? _pollCts;

    public PlateWatchlistService(
        ILogger<PlateWatchlistService> logger,
        IOptions<RecognitionSettings> recognitionOptions,
        IFaceDatabase database)
    {
        _logger = logger;
        _recognition = recognitionOptions.Value;
        _database = database;
    }

    public string FilePath
    {
        get
        {
            string dbPath = _recognition.DatabasePath;

            if (!Path.IsPathRooted(dbPath))
                dbPath = Path.Combine(AppContext.BaseDirectory, dbPath);

            string dir = Path.GetDirectoryName(dbPath) ?? AppContext.BaseDirectory;
            return Path.Combine(dir, "PlateWatchlist.json");
        }
    }

    public void Load()
    {
        lock (_sync)
        {
            LoadCore();
        }
    }

    private void LoadCore()
    {
        List<PlateWatchEntry> dbList;

        try
        {
            dbList = _database.GetPlateWatchEntries().ToList();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Could not read the plate watchlist from the database - keeping the previous list active.");
            return;
        }

        if (dbList.Count == 0 && TryImportLegacyJson())
        {
            try
            {
                dbList = _database.GetPlateWatchEntries().ToList();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "Could not re-read the plate watchlist after the JSON import.");
                return;
            }
        }

        var map = new Dictionary<string, PlateWatchEntry>(StringComparer.Ordinal);

        foreach (var entry in dbList)
        {
            string key = entry.PlateKey.Length > 0
                ? entry.PlateKey
                : PlateWatchRules.Normalize(entry.Plate);

            if (key.Length > 0)
                map[key] = entry;
        }

        _entries = map;

        int vip = dbList.Count(e => string.Equals(e.Category, PlateWatchRules.Vip, StringComparison.OrdinalIgnoreCase));
        int blacklist = dbList.Count(e => string.Equals(e.Category, PlateWatchRules.Blacklist, StringComparison.OrdinalIgnoreCase));

        _logger.LogInformation(
            "Plate watchlist loaded from the database: {Total} entrie(s) ({Vip} VIP, {Blacklist} Blacklist).",
            map.Count, vip, blacklist);
    }

    /// <summary>
    /// One-time migration: when the database table is EMPTY and the old
    /// hand-edited PlateWatchlist.json still exists with entries, import
    /// them and rename the file so a stale copy can never silently
    /// disagree with the database. Returns true when anything was
    /// imported.
    /// </summary>
    private bool TryImportLegacyJson()
    {
        string path = FilePath;

        if (!File.Exists(path))
            return false;

        List<PlateWatchlistEntry> list;

        try
        {
            string json = File.ReadAllText(path);
            list = JsonSerializer.Deserialize<List<PlateWatchlistEntry>>(json, JsonOptions)
                ?? new List<PlateWatchlistEntry>();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Could not parse the legacy PlateWatchlist.json at {Path} - nothing imported; manage the watchlist from the Vehicles page.",
                path);
            return false;
        }

        int imported = 0;

        foreach (var entry in list)
        {
            string key = PlateWatchRules.Normalize(entry.Plate);
            string? category = PlateWatchRules.CanonicalCategory(entry.Category);

            if (key.Length == 0 || category == null)
            {
                _logger.LogWarning(
                    "Legacy watchlist entry skipped during import (plate='{Plate}', category='{Category}').",
                    entry.Plate, entry.Category);
                continue;
            }

            try
            {
                _database.SavePlateWatchEntry(new PlateWatchEntry
                {
                    Plate = entry.Plate.Trim().ToUpperInvariant(),
                    PlateKey = key,
                    Category = category,
                    Notes = string.IsNullOrWhiteSpace(entry.Notes) ? null : entry.Notes.Trim(),
                    CreatedBy = "json-import",
                    CreatedUtc = DateTime.UtcNow
                });
                imported++;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "Legacy watchlist entry '{Plate}' could not be imported.", entry.Plate);
            }
        }

        if (imported > 0)
        {
            try
            {
                _database.SaveAuditEntry(new AuditEntry
                {
                    Username = "system",
                    Action = "PlateWatchImported",
                    Target = "plate-watchlist",
                    Details = $"count={imported}, from={path}"
                });
            }
            catch
            {
                // The import itself succeeded; a failed audit write must
                // not undo that.
            }
        }

        try
        {
            string retired = path + $".imported-{DateTime.Now:yyyyMMdd_HHmmss}";
            File.Move(path, retired);
            _logger.LogInformation(
                "Legacy plate watchlist imported ({Count} entrie(s)) and the file was retired to {Retired}. Manage the watchlist from the Vehicles page from now on.",
                imported, retired);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Imported {Count} entrie(s) but could not rename the legacy file - delete or move {Path} manually so it is not mistaken for the live list.",
                imported, path);
        }

        return imported > 0;
    }

    /// <summary>
    /// Looks up a plate (any formatting) against the watchlist. Tries
    /// an EXACT match first; if none and fuzzy matching is enabled,
    /// tries a close (edit-distance) match. When MULTIPLE watchlist
    /// plates are within tolerance of the same read, the match is
    /// treated as ambiguous and skipped (logged for review) rather
    /// than guessing which one it is - a wrong fuzzy guess is worse
    /// than no match.
    /// </summary>
    public PlateLookupResult Lookup(string plateText)
    {
        string key = PlateWatchRules.Normalize(plateText);

        lock (_sync)
        {
            if (_entries.TryGetValue(key, out var exact))
                return new PlateLookupResult(exact.Category, false, key, 0);

            if (!_recognition.PlateFuzzyMatchEnabled || _entries.Count == 0 || key.Length == 0)
                return new PlateLookupResult("Normal", false, null, 0);

            // Short reads are disproportionately likely to be OCR
            // noise (a fixed edit-distance tolerance is a much looser
            // relative bar on a short string) - require an exact
            // match below the configured length floor.
            if (key.Length < _recognition.PlateFuzzyMatchMinLength)
                return new PlateLookupResult("Normal", false, null, 0);

            var candidates = new List<(string Key, PlateWatchEntry Entry, int Distance)>();

            foreach (var (entryKey, entry) in _entries)
            {
                int distance = LevenshteinDistance(key, entryKey);

                if (distance <= _recognition.PlateFuzzyMatchMaxDistance)
                    candidates.Add((entryKey, entry, distance));
            }

            if (candidates.Count == 0)
                return new PlateLookupResult("Normal", false, null, 0);

            if (candidates.Count > 1)
            {
                _logger.LogWarning(
                    "Plate fuzzy match ambiguous for '{Read}': {Count} watchlist " +
                    "entries within distance {Max} ({Candidates}) - skipping fuzzy " +
                    "match rather than guessing.",
                    key, candidates.Count, _recognition.PlateFuzzyMatchMaxDistance,
                    string.Join(", ", candidates.Select(c => $"{c.Key}(d={c.Distance})")));
                return new PlateLookupResult("Normal", false, null, 0);
            }

            var best = candidates[0];
            return new PlateLookupResult(best.Entry.Category, true, best.Key, best.Distance);
        }
    }

    /// <summary>Classic Levenshtein (edit distance) DP, O(n*m).</summary>
    private static int LevenshteinDistance(string a, string b)
    {
        var d = new int[a.Length + 1, b.Length + 1];

        for (int i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (int j = 0; j <= b.Length; j++) d[0, j] = j;

        for (int i = 1; i <= a.Length; i++)
        {
            for (int j = 1; j <= b.Length; j++)
            {
                int cost = a[i - 1] == b[j - 1] ? 0 : 1;

                d[i, j] = Math.Min(
                    Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1),
                    d[i - 1, j - 1] + cost);
            }
        }

        return d[a.Length, b.Length];
    }

    /// <summary>
    /// Starts the background poll that keeps the in-memory map in sync
    /// with the database (the Vehicles page edits it from another
    /// process, so a FileSystemWatcher no longer applies). Method names
    /// kept from the JSON era so callers did not have to change.
    /// </summary>
    public void StartWatcher()
    {
        _pollCts = new CancellationTokenSource();
        var token = _pollCts.Token;

        _ = Task.Run(async () =>
        {
            int seconds = Math.Max(5, _recognition.PlateWatchlistRefreshSeconds);

            try
            {
                using var timer = new PeriodicTimer(TimeSpan.FromSeconds(seconds));
                while (await timer.WaitForNextTickAsync(token))
                {
                    try
                    {
                        Load();
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex,
                            "Plate watchlist refresh failed; the previous list stays active.");
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
        }, token);
    }

    public void StopWatcher()
    {
        _pollCts?.Cancel();
        _pollCts?.Dispose();
        _pollCts = null;
    }

}
