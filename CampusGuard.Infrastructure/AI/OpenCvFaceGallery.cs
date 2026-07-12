using System.Security.Cryptography;
using CampusGuard.Core.Configuration;
using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CampusGuard.Infrastructure.AI;

/// <summary>
/// Real face gallery. The Enroll folder stays the source of truth
/// (EnrollPath\PersonName\*.jpg); embeddings are cached in the database
/// (FaceEmbeddings, keyed by file SHA-256) so unchanged photos are not
/// re-embedded on every start. Watchlist categories come from a folder
/// name suffix: "Name [VIP]" or "Name [BLACKLIST]" - renaming a folder
/// updates the category on the next start. Thread-safe for concurrent
/// Match() calls after Load().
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

    private readonly List<(string Person, string Category, float[] Embedding)> _templates = new();

    public int PersonCount { get; private set; }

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
        _templates.Clear();
        PersonCount = 0;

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
            return;
        }

        // Existing persons by name, and cached embeddings by
        // (ProfileId, SourceFile) - multiple rows can share a key when a
        // photo was replaced, so match by SHA within the bucket.
        var personsByName = SafeGetPersons().ToDictionary(p => p.Name, p => p);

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
                            _templates.Add((person, category, hit.Embedding));
                            reused++;
                            added++;
                            continue;
                        }
                    }

                    var embedding = TryEmbed(file);

                    if (embedding == null)
                        continue;

                    _templates.Add((person, category, embedding));
                    added++;

                    if (profileId > 0)
                    {
                        try
                        {
                            _database.SaveFaceEmbedding(new FaceEmbedding
                            {
                                ProfileId = profileId,
                                ModelId = DefaultModelId,
                                SourceFile = fileName,
                                FileSha256 = sha,
                                Embedding = embedding
                            });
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
                PersonCount++;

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

        _logger.LogInformation(
            "Gallery loaded: {Persons} person(s), {Templates} template(s), " +
            "{Reused} from database cache.",
            PersonCount,
            TemplateCount,
            reused);
    }

    public FaceMatch Match(float[] embedding)
    {
        string bestPerson = "Unknown";
        string bestCategory = PersonCategory.Normal;
        double bestSim = 0;

        // Read-only after Load(); safe from multiple pipeline threads.
        foreach (var (person, category, template) in _templates)
        {
            double sim = Dot(embedding, template);

            if (sim > bestSim)
            {
                bestSim = sim;
                bestPerson = person;
                bestCategory = category;
            }
        }

        bool isMatch = _templates.Count > 0 && bestSim >= _options.MatchThreshold;

        return new FaceMatch(
            isMatch ? bestPerson : "Unknown",
            bestSim,
            isMatch,
            isMatch ? bestCategory : PersonCategory.Normal);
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

            // Use the largest detected face in the photo.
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
