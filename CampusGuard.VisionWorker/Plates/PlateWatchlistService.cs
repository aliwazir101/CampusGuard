using System.Text.Json;
using System.Text.Json.Serialization;
using CampusGuard.VisionWorker.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CampusGuard.VisionWorker.Plates;

public sealed record PlateWatchlistEntry(
    [property: JsonPropertyName("plate")] string Plate,
    [property: JsonPropertyName("category")] string Category,
    [property: JsonPropertyName("notes")] string? Notes = null);

/// <summary>
/// Vehicle watchlist: a small hand-edited JSON file mapping plate text
/// to a category (VIP / Blacklist). Plates are short alphanumeric
/// strings with no enrollment photo to manage, so a single file (not a
/// folder tree like the face Enroll path) is the natural admin surface.
/// The file is hot-reloaded on change - same live-editing spirit as the
/// Enroll folder - and lookups are separator/case-insensitive, so
/// "LEB-5700", "leb 5700" and "LEB5700" in the file all match a read of
/// "LEB5700" from the camera.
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
    private readonly object _sync = new();

    private Dictionary<string, PlateWatchlistEntry> _entries = new(StringComparer.Ordinal);
    private FileSystemWatcher? _watcher;
    private readonly SemaphoreSlim _reloadGate = new(1, 1);
    private int _reloadPending;

    public PlateWatchlistService(
        ILogger<PlateWatchlistService> logger,
        IOptions<RecognitionSettings> recognitionOptions)
    {
        _logger = logger;
        _recognition = recognitionOptions.Value;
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
        string path = FilePath;

        if (!File.Exists(path))
        {
            try
            {
                string dir = Path.GetDirectoryName(path) ?? AppContext.BaseDirectory;
                Directory.CreateDirectory(dir);

                File.WriteAllText(path,
                    "[\n" +
                    "  // Add plates here (comments and trailing commas are OK):\n" +
                    "  // { \"plate\": \"LEB5700\", \"category\": \"Blacklist\", \"notes\": \"Reported stolen\" },\n" +
                    "  // { \"plate\": \"ABC123\", \"category\": \"VIP\", \"notes\": \"Registrar\" }\n" +
                    "]\n");
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "Could not create default PlateWatchlist.json at {Path}.", path);
            }

            _entries = new Dictionary<string, PlateWatchlistEntry>(StringComparer.Ordinal);

            _logger.LogInformation(
                "Plate watchlist: no entries yet - edit {Path} to add VIP/Blacklist plates.",
                path);
            return;
        }

        try
        {
            string json = File.ReadAllText(path);

            var list = JsonSerializer.Deserialize<List<PlateWatchlistEntry>>(json, JsonOptions)
                ?? new List<PlateWatchlistEntry>();

            var map = new Dictionary<string, PlateWatchlistEntry>(StringComparer.Ordinal);

            foreach (var entry in list)
            {
                string key = Normalize(entry.Plate);

                if (key.Length > 0)
                    map[key] = entry;
            }

            _entries = map;

            int vip = list.Count(e => string.Equals(e.Category, "VIP", StringComparison.OrdinalIgnoreCase));
            int blacklist = list.Count(e => string.Equals(e.Category, "Blacklist", StringComparison.OrdinalIgnoreCase));

            _logger.LogInformation(
                "Plate watchlist loaded: {Total} entrie(s) ({Vip} VIP, {Blacklist} Blacklist) from {Path}.",
                map.Count, vip, blacklist, path);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Could not parse PlateWatchlist.json at {Path} - keeping the previous list active.",
                path);
        }
    }

    /// <summary>Looks up a plate (any formatting) and returns its category, defaulting to "Normal".</summary>
    public string Lookup(string plateText)
    {
        string key = Normalize(plateText);

        lock (_sync)
        {
            return _entries.TryGetValue(key, out var entry) ? entry.Category : "Normal";
        }
    }

    public void StartWatcher()
    {
        try
        {
            string path = FilePath;
            string? dir = Path.GetDirectoryName(path);

            if (string.IsNullOrEmpty(dir))
                return;

            Directory.CreateDirectory(dir);

            _watcher = new FileSystemWatcher(dir, Path.GetFileName(path))
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size
            };

            _watcher.Changed += (_, _) => QueueReload();
            _watcher.Created += (_, _) => QueueReload();
            _watcher.EnableRaisingEvents = true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Plate watchlist watcher could not start; edits will need a worker restart.");
        }
    }

    public void StopWatcher() => _watcher?.Dispose();

    private void QueueReload()
    {
        // Coalesce rapid-fire filesystem events (some editors write in
        // several small writes) into one reload.
        if (Interlocked.Exchange(ref _reloadPending, 1) == 1)
            return;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(800);
                await _reloadGate.WaitAsync();

                try
                {
                    Interlocked.Exchange(ref _reloadPending, 0);
                    _logger.LogInformation("Plate watchlist file changed - reloading...");
                    Load();
                }
                finally
                {
                    _reloadGate.Release();
                }
            }
            catch (Exception ex)
            {
                Interlocked.Exchange(ref _reloadPending, 0);
                _logger.LogWarning(ex, "Plate watchlist reload failed; previous list stays active.");
            }
        });
    }

    private static string Normalize(string plate)
    {
        var chars = plate
            .Where(char.IsLetterOrDigit)
            .Select(char.ToUpperInvariant)
            .ToArray();

        return new string(chars);
    }
}
