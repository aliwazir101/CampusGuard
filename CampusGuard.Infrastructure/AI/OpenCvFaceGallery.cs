using System.Security.Cryptography;
using CampusGuard.Core.Configuration;
using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CampusGuard.Infrastructure.AI;

/// <summary>
/// Real face gallery. The Enroll folder is the SINGLE source of truth
/// (EnrollPath\PersonName\*.jpg) and Load() makes the database mirror it:
///
///  - embeddings are cached in FaceEmbeddings keyed by file SHA-256, so
///    unchanged photos are never re-embedded; rows whose photo was
///    removed or replaced are PRUNED;
///  - "Name [VIP]" / "Name [BLACKLIST]" folder suffixes are synced into
///    the Watchlists/WatchlistEntries tables (added on suffix, removed
///    when the suffix goes away or the folder is deleted).
///
/// Load() builds a fresh template snapshot and swaps it in atomically,
/// so it is safe to call WHILE Match() runs on pipeline threads - this
/// is what makes the live Enroll-folder reload possible.
/// </summary>
public class OpenCvFaceGallery : IFaceGallery
{
    private static readonly string[] ImagePatterns = { "*.jpg", "*.jpeg", "*.png", "*.bmp" };

    // Seeded by SqliteFaceDatabase.SeedInitialData as the first row.
    private const int DefaultModelId = 1;

    private readonly ILogger<OpenCvFaceGallery> _logger;
    private readonly IFaceDetector _detector;
    private readonly IFaceAligner _aligner;
    private readonly IFaceEmbedder _embedder;
    private readonly IFaceDatabase _database;
    private readonly RecognitionOptions _options;
    private readonly object _loadSync = new();

    private volatile List<(string Person, string Category, float[] Embedding)> _templates = new();
    private volatile int _personCount;

    public int PersonCount => _personCount;

    public int TemplateCount => _templates.Count;

    public OpenCvFaceGallery(
        ILogger<OpenCvFaceGallery> logger,
        IFaceDetector detector,
        IFaceAligner aligner,
        IFaceEmbedder embedder,
        IFaceDatabase database,
        IOptions<RecognitionOptions> options)
    {
        _logger = logger;
        _detector = detector;
        _aligner = aligner;
        _embedder = embedder;
        _database = database;
        _options = options.Value;
    }

    public void Load()
    {
        // Serialize concurrent reloads (watcher + manual); Match() keeps
        // reading the previous snapshot until the swap at the end.
        lock (_loadSync)
        {
            LoadCore();
        }
    }

    private void LoadCore()
    {
        var templates = new List<(string Person, string Category, float[] Embedding)>();
        int personCount = 0;

        string root = Path.IsPathRooted(_options.EnrollPath)
            ? _options.EnrollPath
            : Path.Combine(AppContext.BaseDirectory, _options.EnrollPath);

        if (!Directory.Exists(root))
        {
            _logger.LogWarning(
                "Enroll folder not found: {Path}. Create one sub-folder per " +
                "person with 2-5 clear face photos each (or run --enroll " +
                "\"Person Name\"). Every face will be reported as Unknown " +
                "until then.",
                root);

            _templates = templates;
            _personCount = 0;
            return;
        }

        var personsByName = SafeGetPersons().ToDictionary(p => p.Name, p => p);

        // Cached embeddings by (ProfileId, SourceFile); a bucket can hold
        // multiple rows when a photo was replaced - matched by SHA, the
        // rest pruned below.
        var cache = new Dictionary<(int ProfileId, string File), List<FaceEmbedding>>();

        if (_database.IsAvailable)
        {
            try
            {
                foreach (var embedding in _database.LoadActiveEmbeddings())
                {
                    var key = (embedding.ProfileId, embedding.SourceFile);

                    if (!cache.TryGetValue(key, out var bucket))
                    {
                        bucket = new List<FaceEmbedding>();
                        cache[key] = bucket;
                    }

                    bucket.Add(embedding);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "Could not read cached embeddings - re-embedding everything.");
                cache.Clear();
            }
        }

        int reused = 0;
        var liveRowIds = new HashSet<int>();
        var scannedCategories = new Dictionary<int, string>(); // personId -> category

        foreach (string personDir in Directory.GetDirectories(root).OrderBy(d => d))
        {
            var (person, category) = ParseFolderName(Path.GetFileName(personDir));

            int personId = EnsurePerson(personsByName, person);
            int profileId = personId > 0 ? EnsureDefaultProfile(personId) : -1;

            int added = 0;

            foreach (string pattern in ImagePatterns)
            {
                foreach (string file in Directory.GetFiles(personDir, pattern))
                {
                    string fileName = Path.GetFileName(file);
                    string sha;

                    try
                    {
                        sha = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Unreadable file skipped: {File}", file);
                        continue;
                    }

                    if (profileId > 0 &&
                        cache.TryGetValue((profileId, fileName), out var bucket))
                    {
                        var hit = bucket.FirstOrDefault(b => b.FileSha256 == sha);

                        if (hit != null && hit.Embedding.Length > 0)
                        {
                            templates.Add((person, category, hit.Embedding));
                            liveRowIds.Add(hit.Id);
                            reused++;
                            added++;
                            continue;
                        }
                    }

                    var embedding = TryEmbed(file);

                    if (embedding == null)
                        continue;

                    templates.Add((person, category, embedding));
                    added++;

                    if (profileId > 0)
                    {
                        try
                        {
                            int rowId = _database.SaveFaceEmbedding(new FaceEmbedding
                            {
                                ProfileId = profileId,
                                ModelId = DefaultModelId,
                                SourceFile = fileName,
                                FileSha256 = sha,
                                Embedding = embedding
                            });

                            if (rowId > 0)
                                liveRowIds.Add(rowId);
                        }
                        catch (Exception ex)
                        {
                            _logger.LogWarning(ex,
                                "Could not cache embedding for {File}.", file);
                        }
                    }
                }
            }

            if (added > 0)
            {
                personCount++;

                if (personId > 0)
                    scannedCategories[personId] = category;

                if (category == PersonCategory.Normal)
                {
                    _logger.LogInformation(
                        "Enrolled {Person}: {Count} template(s).", person, added);
                }
                else
                {
                    _logger.LogInformation(
                        "Enrolled {Person} [{Category}]: {Count} template(s).",
                        person, category, added);
                }
            }
            else
            {
                _logger.LogWarning(
                    "No usable face images for {Person} in {Dir}.", person, personDir);
            }
        }

        int pruned = PruneStaleEmbeddings(cache, liveRowIds);
        SyncWatchlists(scannedCategories);

        // Atomic swap: pipeline threads see either the old snapshot or the
        // new one, never a half-built list.
        _templates = templates;
        _personCount = personCount;

        if (pruned > 0)
        {
            _logger.LogInformation(
                "Gallery loaded: {Persons} person(s), {Templates} template(s), " +
                "{Reused} from database cache, {Pruned} stale row(s) pruned.",
                personCount, templates.Count, reused, pruned);
        }
        else
        {
            _logger.LogInformation(
                "Gallery loaded: {Persons} person(s), {Templates} template(s), " +
                "{Reused} from database cache.",
                personCount, templates.Count, reused);
        }
    }

    public FaceMatch Match(float[] embedding)
    {
        var snapshot = _templates;

        string bestPerson = "Unknown";
        string bestCategory = PersonCategory.Normal;
        double bestSim = 0;

        foreach (var (person, category, template) in snapshot)
        {
            double sim = Dot(embedding, template);

            if (sim > bestSim)
            {
                bestSim = sim;
                bestPerson = person;
                bestCategory = category;
            }
        }

        bool isMatch = snapshot.Count > 0 && bestSim >= _options.MatchThreshold;

        return new FaceMatch(
            isMatch ? bestPerson : "Unknown",
            bestSim,
            isMatch,
            isMatch ? bestCategory : PersonCategory.Normal);
    }

    /// <summary>
    /// Deletes cached embedding rows whose photo no longer exists in the
    /// Enroll folder (or was replaced by a different file with the same
    /// name) - the database mirrors the folder.
    /// </summary>
    private int PruneStaleEmbeddings(
        Dictionary<(int ProfileId, string File), List<FaceEmbedding>> cache,
        HashSet<int> liveRowIds)
    {
        if (!_database.IsAvailable)
            return 0;

        int pruned = 0;

        foreach (var bucket in cache.Values)
        {
            foreach (var row in bucket)
            {
                if (liveRowIds.Contains(row.Id))
                    continue;

                try
                {
                    _database.DeleteFaceEmbedding(row.Id);
                    pruned++;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex,
                        "Could not prune stale embedding row {Id}.", row.Id);
                }
            }
        }

        return pruned;
    }

    /// <summary>
    /// Mirrors folder-suffix categories into Watchlists/WatchlistEntries:
    /// "[VIP]" / "[BLACKLIST]" add membership; removing the suffix (or the
    /// whole folder) removes it. The folder stays the source of truth.
    /// </summary>
    private void SyncWatchlists(Dictionary<int, string> scannedCategories)
    {
        if (!_database.IsAvailable)
            return;

        try
        {
            var watchlists = _database.GetWatchlists()
                .ToDictionary(w => w.Name, w => w, StringComparer.OrdinalIgnoreCase);

            if (!watchlists.TryGetValue("VIP", out var vip) ||
                !watchlists.TryGetValue("Blacklist", out var blacklist))
            {
                _logger.LogWarning(
                    "Watchlists 'VIP'/'Blacklist' not found - skipping watchlist sync.");
                return;
            }

            // Current membership: personId -> watchlist name.
            var current = new Dictionary<int, string>();

            foreach (var entry in _database.GetWatchlistEntries(vip.Id))
                current[entry.PersonId] = PersonCategory.Vip;

            foreach (var entry in _database.GetWatchlistEntries(blacklist.Id))
                current[entry.PersonId] = PersonCategory.Blacklist;

            // Desired membership from the folder scan.
            foreach (var (personId, category) in scannedCategories)
            {
                current.TryGetValue(personId, out var existing);

                if (category == existing)
                    continue;

                if (existing != null)
                    _database.DeleteWatchlistEntriesForPerson(personId);

                if (category == PersonCategory.Vip || category == PersonCategory.Blacklist)
                {
                    _database.SaveWatchlistEntry(new WatchlistEntry
                    {
                        WatchlistId = category == PersonCategory.Vip ? vip.Id : blacklist.Id,
                        PersonId = personId,
                        Notes = "Synced from Enroll folder suffix"
                    });

                    _logger.LogInformation(
                        "Watchlist sync: person {Id} -> {Category}.", personId, category);
                }
                else
                {
                    _logger.LogInformation(
                        "Watchlist sync: person {Id} membership removed.", personId);
                }
            }

            // Members whose folder disappeared entirely.
            foreach (var personId in current.Keys.Where(id => !scannedCategories.ContainsKey(id)))
            {
                _database.DeleteWatchlistEntriesForPerson(personId);
                _logger.LogInformation(
                    "Watchlist sync: person {Id} membership removed (folder gone).", personId);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Watchlist sync failed; folder categories still apply.");
        }
    }

    private static (string Person, string Category) ParseFolderName(string folderName)
    {
        const string vipSuffix = "[VIP]";
        const string blacklistSuffix = "[BLACKLIST]";

        string trimmed = folderName.Trim();

        if (trimmed.EndsWith(vipSuffix, StringComparison.OrdinalIgnoreCase))
            return (trimmed[..^vipSuffix.Length].Trim(), PersonCategory.Vip);

        if (trimmed.EndsWith(blacklistSuffix, StringComparison.OrdinalIgnoreCase))
            return (trimmed[..^blacklistSuffix.Length].Trim(), PersonCategory.Blacklist);

        return (trimmed, PersonCategory.Normal);
    }

    private IEnumerable<Person> SafeGetPersons()
    {
        if (!_database.IsAvailable)
            return Enumerable.Empty<Person>();

        try
        {
            return _database.GetPersons().ToList();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not list persons.");
            return Enumerable.Empty<Person>();
        }
    }

    private int EnsurePerson(Dictionary<string, Person> byName, string name)
    {
        if (!_database.IsAvailable)
            return -1;

        if (byName.TryGetValue(name, out var existing))
            return existing.Id;

        try
        {
            int id = _database.SavePerson(new Person
            {
                // RegistrationNo is UNIQUE NOT NULL in the schema; the
                // enrollment folder name is the natural unique key here.
                RegistrationNo = name,
                Name = name,
                PersonType = "Student",
                Status = "Active"
            });

            if (id > 0)
                byName[name] = new Person { Id = id, Name = name };

            return id;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not upsert person {Person}.", name);
            return -1;
        }
    }

    private int EnsureDefaultProfile(int personId)
    {
        try
        {
            var existing = _database.GetFaceProfiles(personId).FirstOrDefault();

            if (existing != null)
                return existing.Id;

            return _database.SaveFaceProfile(new FaceProfile
            {
                PersonId = personId,
                EnrollQualityScore = 1.0,
                IsDefault = true
            });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Could not ensure face profile for person {Id}.", personId);
            return -1;
        }
    }

    private float[]? TryEmbed(string imagePath)
    {
        try
        {
            byte[] bytes = File.ReadAllBytes(imagePath);

            var faces = _detector.Detect(bytes);

            if (faces.Length == 0)
            {
                _logger.LogWarning("No face found in {File}", imagePath);
                return null;
            }

            var face = faces
                .OrderByDescending(f => (long)f.Box.Width * f.Box.Height)
                .First();

            byte[] aligned = _aligner.AlignAndCrop(bytes, face);

            if (aligned.Length == 0)
                return null;

            return _embedder.GetEmbedding(aligned);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to enroll {File}", imagePath);
            return null;
        }
    }

    private static double Dot(float[] a, float[] b)
    {
        // Both embeddings are L2-normalized, so the dot product IS the
        // cosine similarity.
        double sum = 0;
        int n = Math.Min(a.Length, b.Length);

        for (int i = 0; i < n; i++)
            sum += (double)a[i] * b[i];

        return sum;
    }
}
