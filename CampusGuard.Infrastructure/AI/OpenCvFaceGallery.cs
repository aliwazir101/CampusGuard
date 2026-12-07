using System.Security.Cryptography;
using System.Text;
using CampusGuard.Core.Application.Persons;
using CampusGuard.Core.Configuration;
using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Persistence;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CampusGuard.Infrastructure.AI;

/// <summary>
/// Real face gallery. Canonical enrollment folders are keyed by stable
/// PersonId (for example "person-00000042 - Display Name [VIP]"). The
/// readable name is decorative: a rename never changes matching identity.
///
/// Legacy name-only folders are accepted only when they map to exactly one
/// database person. They are migrated to the canonical PersonId format on a
/// best-effort basis; ambiguous or orphaned canonical folders are skipped
/// fail-closed instead of being attached to the wrong person.
///
/// Embeddings are cached by PersonId/profile plus a stable source key, and
/// Load() atomically swaps a fresh template snapshot while Match() continues
/// reading the previous one.
/// </summary>
public class OpenCvFaceGallery : IFaceGallery, IFaceGalleryTemplateSnapshot
{
    private static readonly string[] ImagePatterns = { "*.jpg", "*.jpeg", "*.png", "*.bmp" };
    private const int DefaultModelId = 1;

    private sealed record GalleryTemplate(
        int PersonId,
        string PersonName,
        string Category,
        float[] Embedding);

    private sealed record EnrollmentDirectory(
        string Path,
        Person Person,
        string Category,
        bool WasLegacy);

    private sealed record PendingGalleryTemplate(
        int PersonId,
        string PersonName,
        string Category,
        int ProfileId,
        string FileName,
        string SourceKey,
        string FileSha256,
        float[] Embedding);

    private readonly ILogger<OpenCvFaceGallery> _logger;
    private readonly IFaceDetector _detector;
    private readonly IFaceAligner _aligner;
    private readonly IFaceEmbedder _embedder;
    private readonly IFaceDatabase _database;
    private readonly RecognitionOptions _options;
    private readonly object _loadSync = new();

    private sealed record GallerySnapshot(
        List<GalleryTemplate> Templates, int PersonCount, GalleryHealth Health);
    private volatile GallerySnapshot _snapshot = new(new(), 0, new(GalleryLoadState.NotLoaded));

    // R2.1: session-level dedupe - a conflicting file is logged on every
    // load but raises one operational alert per worker session. Fresh
    // templates are screened in a complete two-pass candidate set before
    // any one of them can be cached or published.
    private readonly HashSet<string> _screeningAlertKeys = new(StringComparer.Ordinal);
    private bool _conflictAuditAlerted;

    public int PersonCount => _snapshot.PersonCount;
    public int TemplateCount => _snapshot.Templates.Count;
    public GalleryLoadState LoadState => _snapshot.Health.State;
    public GalleryHealth Health => _snapshot.Health;
    private GalleryFailure _loadFailure;
    private readonly HashSet<string> _reportedInputIssues = new(StringComparer.Ordinal);
    private readonly HashSet<string> _currentInputIssues = new(StringComparer.Ordinal);
    private int _rejectedInputs;
    // REC-1 R1: rejections another load can heal by itself (see GalleryHealth).
    private int _retryableInputs;
    // REC-1 R1: photos rejected for their content, by stable source key and
    // SHA-256. The same bytes give the same answer, so a later load repeats the
    // rejection without running detection again. Only keys seen by the last
    // completed scan are kept, so a removed or replaced photo drops out.
    private Dictionary<string, string> _settledRejections = new(StringComparer.Ordinal);

    private static bool IsIsolatableReadFailure(Exception error) =>
        error is FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException ||
        error is IOException && (error.HResult & 0xffff) is 32 or 33; // file sharing/lock only

    private void RejectInput(int personId, string file, string reason, bool countInput = true, bool retryable = false)
    {
        if (countInput) _rejectedInputs++;
        if (retryable) _retryableInputs++;
        // No absolute path, display name, bytes or exception payload. The source
        // identifier remains relative to the canonical PersonId enrollment folder.
        string source = $"person-{personId:D8}/" + Uri.EscapeDataString(Path.GetFileName(file));
        string key = source + ":" + reason;
        _currentInputIssues.Add(key);
        if (_reportedInputIssues.Add(key))
            _logger.LogWarning("Enrollment input rejected: PersonId {PersonId}, source {Source}, reason {Reason}. Repair or replace this photo.", personId, source, reason);
    }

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
        lock (_loadSync)
        {
            var previous = _snapshot.Health;
            _loadFailure = GalleryFailure.InfrastructureUnavailable;
            _currentInputIssues.Clear();
            _rejectedInputs = 0;
            _retryableInputs = 0;
            try
            {
                LoadCore();
                if (previous.State == GalleryLoadState.Failed)
                    _logger.LogInformation("Face gallery recovered after a successful reload.");
            }
            catch (Exception error)
            {
                // Retain the last-good data, but DO NOT serve it after failure:
                // deleted enrollment/changed authorization may not be reflected.
                // The previous snapshot remains usable only during an active reload.
                var failure = error is FaceModelUnavailableException ? GalleryFailure.ModelRestartRequired : _loadFailure;
                _snapshot = _snapshot with { Health = new(GalleryLoadState.Failed, failure, CoverageRevision: _snapshot.Health.CoverageRevision + 1) };
                if (previous.State != GalleryLoadState.Failed || previous.Failure != failure)
                    _logger.LogWarning("Face gallery unavailable ({Reason}); {Action}.", failure,
                        failure == GalleryFailure.ModelRestartRequired ? "repair model installation and restart worker" : "automatic retry pending");
            }
        }
    }

    private void LoadCore()
    {
        var templates = new List<GalleryTemplate>();

        string root = Path.IsPathRooted(_options.EnrollPath)
            ? _options.EnrollPath
            : Path.Combine(AppContext.BaseDirectory, _options.EnrollPath);

        if (!Directory.Exists(root)) throw new IOException("Enrollment root unavailable.");
        if (!_embedder.IsAvailable) throw new FaceModelUnavailableException();
        _detector.CheckAvailability();
        _loadFailure = GalleryFailure.DatabaseUnavailable;
        if (!_database.IsAvailable) throw new InvalidOperationException("Database unavailable.");

        var persons = _database.GetPersons().ToList();
        var personsById = persons.ToDictionary(p => p.Id);
        var personsByName = persons
            .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        _loadFailure = GalleryFailure.IntegrityFailure;
        var directories = ResolveEnrollmentDirectories(
            root, persons, personsById, personsByName);

        // Cached embeddings by (ProfileId, stable PersonId/file key). A
        // bucket may contain multiple rows when a photo was replaced; SHA
        // chooses the live row and the rest are pruned below.
        var cache = new Dictionary<(int ProfileId, string SourceKey), List<FaceEmbedding>>();

        _loadFailure = GalleryFailure.DatabaseUnavailable;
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

        // Persisted face profiles define the expected enrollment roster, even
        // when every photo/folder disappears. Card-only people without profiles
        // are not enrolled. Inactive people stay in the roster; explicit person
        // deletion removes them. Resolved folders include first-time enrollment.
        var requiredPersonIds = persons.Where(p => _database.GetFaceProfiles(p.Id).Any())
            .Select(p => p.Id).Concat(directories.Select(d => d.Person.Id)).ToHashSet();

        int reused = 0;
        var liveRowIds = new HashSet<int>();
        var scannedCategories = new Dictionary<int, string>();
        var pendingTemplates = new List<PendingGalleryTemplate>();
        var addedByPerson = new Dictionary<int, int>();
        var settledRejections = new Dictionary<string, string>(StringComparer.Ordinal);
        var approvedOverrideKeys = LoadApprovedEnrollmentOverrideKeys();
        // REC-1 R2a.1: what this load scanned and which cached rows it keeps.
        var scannedFiles = new List<(int PersonId, string FileName, string FileSha256)>();
        var keptTemplates = new Dictionary<int, (int ProfileId, string SourceKey, string FileSha256)>(); // by row Id

        foreach (var enrollment in directories.OrderBy(x => x.Person.Id))
        {
            int personId = enrollment.Person.Id;
            _loadFailure = GalleryFailure.DatabaseUnavailable;
            int profileId = EnsureDefaultProfile(personId);
            if (profileId <= 0) throw new InvalidOperationException("Face profile unavailable.");

            _loadFailure = GalleryFailure.InfrastructureUnavailable;
            foreach (string pattern in ImagePatterns)
            {
                foreach (string file in Directory.GetFiles(enrollment.Path, pattern)
                             .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
                {
                    string fileName = Path.GetFileName(file);
                    string sourceKey = EnrollmentFolderIdentity.StableSourceKey(personId, fileName);
                    string sha;

                    try
                    {
                        sha = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));
                    }
                    catch (Exception error) when (IsIsolatableReadFailure(error))
                    {
                        RejectInput(personId, file, "ReadFailed", retryable: true);
                        scannedFiles.Add((personId, fileName, GalleryScanFingerprint.UnreadableFile));
                        continue;
                    }

                    scannedFiles.Add((personId, fileName, sha));

                    if (profileId > 0 &&
                        cache.TryGetValue((profileId, sourceKey), out var bucket))
                    {
                        var hit = bucket.FirstOrDefault(b => b.FileSha256 == sha);

                        if (hit != null && !FaceEmbeddingValidation.IsValid(hit.Embedding, _embedder.EmbeddingDimensions))
                        {
                            // The row is rewritten below; the next load finds it valid.
                            RejectInput(personId, file, "InvalidCachedTemplate-Reembedding", retryable: true);
                            hit = null;
                        }
                        if (hit != null)
                        {
                            templates.Add(new GalleryTemplate(
                                personId,
                                enrollment.Person.Name,
                                enrollment.Category,
                                hit.Embedding));
                            liveRowIds.Add(hit.Id);
                            keptTemplates[hit.Id] = (hit.ProfileId, hit.SourceFile, hit.FileSha256);
                            reused++;
                            addedByPerson.TryGetValue(personId, out int cachedCount);
                            addedByPerson[personId] = cachedCount + 1;
                            continue;
                        }
                    }

                    string settledKey = sourceKey + ":" + sha;
                    if (_settledRejections.TryGetValue(settledKey, out string? settledReason))
                    {
                        settledRejections[settledKey] = settledReason;
                        RejectInput(personId, file, settledReason);
                        continue;
                    }

                    _loadFailure = GalleryFailure.InferenceFailed;
                    float[]? embedding;
                    try { embedding = TryEmbed(file); }
                    catch (InvalidFaceInputException)
                    {
                        settledRejections[settledKey] = "DecodeFailed";
                        RejectInput(personId, file, "DecodeFailed");
                        continue;
                    }
                    catch (Exception error) when (IsIsolatableReadFailure(error))
                    {
                        RejectInput(personId, file, "ReadFailed", retryable: true);
                        scannedFiles[^1] = (personId, fileName, GalleryScanFingerprint.UnreadableFile); // never screened
                        continue;
                    }
                    if (embedding == null)
                    {
                        settledRejections[settledKey] = "FaceQualityRejected";
                        RejectInput(personId, file, "FaceQualityRejected");
                        continue;
                    }
                    _loadFailure = GalleryFailure.InfrastructureUnavailable;

                    pendingTemplates.Add(new PendingGalleryTemplate(
                        personId,
                        enrollment.Person.Name,
                        enrollment.Category,
                        profileId,
                        fileName,
                        sourceKey,
                        sha,
                        embedding));
                }
            }
        }

        // R2.1 two-pass fail-closed screening. No fresh template is added
        // or cached until every fresh candidate has been embedded. Each
        // candidate is then compared against the complete established
        // gallery AND the complete fresh candidate set. If two fresh
        // identities conflict, both candidate templates are skipped; the
        // result is independent of PersonId or directory load order.
        var completeScreeningSet = ProjectForScreening(templates).ToList();
        completeScreeningSet.AddRange(
            pendingTemplates.Select(candidate =>
                (
                    candidate.PersonId,
                    candidate.PersonName,
                    candidate.Category,
                    candidate.Embedding
                )));

        foreach (var candidate in pendingTemplates)
        {
            if (_options.EnrollmentScreeningThreshold > 0)
            {
                var conflict = EnrollmentScreener.FindBestOtherPersonMatch(
                    candidate.Embedding,
                    completeScreeningSet,
                    candidate.PersonId,
                    _options.EnrollmentScreeningThreshold);

                if (conflict is { } hit)
                {
                    string overrideKey = EnrollmentOverrideKey(
                        candidate.PersonId,
                        candidate.SourceKey,
                        candidate.FileSha256);

                    if (approvedOverrideKeys.Contains(overrideKey))
                    {
                        _logger.LogWarning(
                            "ENROLLMENT SCREENING: audited administrator override honored for " +
                            "PersonId {PersonId} ({Person}), file '{File}', conflicting with " +
                            "PersonId {OtherId} ({Other}) at {Sim:F2}.",
                            candidate.PersonId,
                            candidate.PersonName,
                            candidate.FileName,
                            hit.PersonId,
                            hit.PersonName,
                            hit.Similarity);
                    }
                    else
                    {
                        RejectInput(candidate.PersonId, candidate.FileName, "EnrollmentScreeningRejected");
                        HandleLoadScreeningConflict(
                            candidate.PersonId,
                            candidate.PersonName,
                            candidate.FileName,
                            hit);
                        continue;
                    }
                }
            }

            templates.Add(new GalleryTemplate(
                candidate.PersonId,
                candidate.PersonName,
                candidate.Category,
                candidate.Embedding));

            addedByPerson.TryGetValue(
                candidate.PersonId,
                out int acceptedCount);
            addedByPerson[candidate.PersonId] = acceptedCount + 1;

            if (candidate.ProfileId > 0)
            {
                _loadFailure = GalleryFailure.DatabaseUnavailable;
                try
                {
                    int rowId = _database.SaveFaceEmbedding(new FaceEmbedding
                    {
                        ProfileId = candidate.ProfileId,
                        ModelId = DefaultModelId,
                        SourceFile = candidate.SourceKey,
                        FileSha256 = candidate.FileSha256,
                        Embedding = candidate.Embedding
                    });

                    if (rowId <= 0) throw new InvalidOperationException("Embedding cache write failed.");
                    liveRowIds.Add(rowId);
                    keptTemplates[rowId] = (candidate.ProfileId, candidate.SourceKey, candidate.FileSha256);
                }
                catch
                {
                    throw new InvalidOperationException("Embedding cache write failed.");
                }
            }
        }

        foreach (var enrollment in directories
                     .GroupBy(item => item.Person.Id)
                     .Select(group => group.First())
                     .OrderBy(item => item.Person.Id))
        {
            int personId = enrollment.Person.Id;
            int added = addedByPerson.TryGetValue(personId, out int count)
                ? count
                : 0;

            // A damaged photo must not erase blacklist/VIP membership. Folder
            // removal still follows the existing category deletion policy.
            scannedCategories[personId] = enrollment.Category;
            if (added > 0)
            {

                _logger.LogInformation(
                    "Enrolled PersonId {PersonId} ({Person}) [{Category}]: {Count} template(s){Legacy}.",
                    personId,
                    enrollment.Person.Name,
                    enrollment.Category,
                    added,
                    enrollment.WasLegacy ? " from legacy folder" : string.Empty);
            }
            else
            {
                RejectInput(personId, "", "NoUsableTemplates-ReviewRequired", countInput: false);
            }
        }

        _loadFailure = GalleryFailure.DatabaseUnavailable;
        int pruned = PruneStaleEmbeddings(cache, liveRowIds);
        SyncWatchlists(scannedCategories);
        RecordScanState(scannedFiles, keptTemplates);

        RunCrossPersonAudit(templates);
        var uncovered = requiredPersonIds
            .Where(id => !addedByPerson.TryGetValue(id, out int count) || count == 0).Order().ToArray();
        foreach (int id in uncovered)
            RejectInput(id, "", "NoUsableTemplates-ReviewRequired", countInput: false);
        long coverageRevision = _snapshot.Health.CoverageRevision +
            (_snapshot.Health.HasCoverageGap != (uncovered.Length > 0) ? 1 : 0);
        var state = _rejectedInputs > 0 || uncovered.Length > 0 ? GalleryLoadState.Degraded
            : templates.Count == 0 ? GalleryLoadState.Empty : GalleryLoadState.Ready;
        _snapshot = new(templates, templates.Select(t => t.PersonId).Distinct().Count(),
            new(state, RejectedInputs: _rejectedInputs, UncoveredPersonIds: Array.AsReadOnly(uncovered), CoverageRevision: coverageRevision,
                RetryableInputs: _retryableInputs));
        _settledRejections = settledRejections;
        _reportedInputIssues.IntersectWith(_currentInputIssues);

        _logger.LogInformation(
            "Gallery loaded: {Persons} person(s), {Templates} template(s), " +
            "{Reused} from database cache, {Pruned} stale row(s) pruned.",
            _snapshot.PersonCount, templates.Count, reused, pruned);
    }

    /// <summary>
    /// REC-1 R2a.1: after the cache is written and pruned, record what this load
    /// scanned and kept, so the dashboard can tell whether the cached templates
    /// still describe the Enroll folder before it screens a camera template.
    /// Best effort: recognition never depends on it. If the write fails, the
    /// older record no longer matches the folder and cache (or describes them
    /// exactly), so the dashboard refuses rather than screening on a stale set.
    /// </summary>
    private void RecordScanState(
        List<(int PersonId, string FileName, string FileSha256)> scannedFiles,
        Dictionary<int, (int ProfileId, string SourceKey, string FileSha256)> keptTemplates)
    {
        try
        {
            if (!_database.SaveGalleryScanState(new GalleryScanState
                {
                    Fingerprint = GalleryScanFingerprint.Compute(scannedFiles, keptTemplates.Values),
                    FileCount = scannedFiles.Count,
                    TemplateCount = keptTemplates.Count,
                    CompletedUtc = DateTime.UtcNow
                }))
                _logger.LogWarning("Gallery scan state was not saved; camera templates are refused until the next load saves it.");
        }
        catch (Exception error)
        {
            _logger.LogWarning("Gallery scan state was not saved ({Error}); camera templates are refused until the next load saves it.",
                error.GetType().Name);
        }
    }

    public FaceMatch Match(float[] embedding)
    {
        var current = _snapshot;
        if (!current.Health.CanMatch)
            throw new InvalidOperationException("Face gallery unavailable.");
        if (!FaceEmbeddingValidation.IsValid(embedding, _embedder.EmbeddingDimensions))
            throw new InvalidOperationException("Invalid face embedding.");
        var snapshot = current.Templates;

        // R1: top-2-distinct scan + margin/review policy (FaceMatcher).
        var top = FaceMatcher.ScanTopTwoDistinct(ProjectSimilarities(snapshot, embedding));
        var decision = FaceMatcher.Decide(
            top, _options.MatchThreshold, _options.MatchMargin, _options.ReviewThreshold);

        string bestPerson = "Unknown";
        string bestCategory = PersonCategory.Normal;

        if (top.BestPersonId is int bestId)
        {
            foreach (var template in snapshot)
            {
                if (template.PersonId == bestId)
                {
                    bestPerson = template.PersonName;
                    bestCategory = template.Category;
                    break;
                }
            }
        }

        if (decision.ReviewCandidate)
        {
            _logger.LogDebug(
                "Review-band face score: best {Best:F3} ({Person}) second-best " +
                "{Second:F3} - not accepted (threshold {Thr:F2}, margin {Margin:F2}).",
                top.BestSimilarity, bestPerson,
                top.SecondBestDistinctSimilarity,
                _options.MatchThreshold, _options.MatchMargin);
        }

        var match = new FaceMatch(
            decision.IsMatch ? top.BestPersonId : null,
            decision.IsMatch ? bestPerson : "Unknown",
            top.BestSimilarity,
            decision.IsMatch,
            decision.IsMatch ? bestCategory : PersonCategory.Normal,
            top.SecondBestDistinctSimilarity,
            decision.ReviewCandidate, CoverageRevision: current.Health.CoverageRevision,
            BestCandidateId: top.BestPersonId);
        // A removed competitor can make a previously ambiguous score win.
        // No candidate is authoritative while required identities are uncovered.
        return current.Health.HasCoverageGap ? match.AsCoverageReview() : match;
    }

    private HashSet<string> LoadApprovedEnrollmentOverrideKeys()
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);

        try
        {
            foreach (var audit in _database.GetRecentAuditEntries(int.MaxValue))
            {
                if (!string.Equals(
                    audit.Action,
                    "EnrollmentScreeningOverrideFile",
                    StringComparison.Ordinal))
                {
                    continue;
                }

                if (!TryParsePersonId(audit.Target, out int personId))
                    continue;

                string? sourceKey = ReadAuditDetail(audit.Details, "sourceKey");
                string? sha256 = ReadAuditDetail(audit.Details, "sha256");

                if (string.IsNullOrWhiteSpace(sourceKey) ||
                    string.IsNullOrWhiteSpace(sha256))
                {
                    continue;
                }

                keys.Add(EnrollmentOverrideKey(personId, sourceKey, sha256));
            }
        }
        catch
        {
            throw new InvalidOperationException("Enrollment policy unavailable.");
        }

        return keys;
    }

    private static bool TryParsePersonId(string? target, out int personId)
    {
        personId = 0;

        if (string.IsNullOrWhiteSpace(target))
            return false;

        const string prefix = "PersonId ";

        if (!target.StartsWith(prefix, StringComparison.Ordinal))
            return false;

        return int.TryParse(target[prefix.Length..].Trim(), out personId) &&
            personId > 0;
    }

    private static string? ReadAuditDetail(string? details, string key)
    {
        if (string.IsNullOrWhiteSpace(details))
            return null;

        string prefix = key + "=";

        foreach (string part in details.Split(
                     ';',
                     StringSplitOptions.RemoveEmptyEntries |
                     StringSplitOptions.TrimEntries))
        {
            if (part.StartsWith(prefix, StringComparison.Ordinal))
                return part[prefix.Length..];
        }

        return null;
    }

    private static string EnrollmentOverrideKey(
        int personId,
        string sourceKey,
        string sha256) =>
        $"{personId}|{sourceKey}|{sha256.ToUpperInvariant()}";

    private static IEnumerable<(int PersonId, string Name, string Category, float[] Embedding)>
        ProjectForScreening(List<GalleryTemplate> templates)
    {
        foreach (var template in templates)
            yield return (template.PersonId, template.PersonName, template.Category, template.Embedding);
    }

    private void HandleLoadScreeningConflict(
        int personId, string personName, string fileName, EnrollmentScreener.ScreeningHit hit)
    {
        string key = personId + "|" + fileName;
        if (!_screeningAlertKeys.Add(key))
            return;

        _logger.LogError(
            "ENROLLMENT SCREENING: file '{File}' of PersonId {PersonId} ({Person}) matches " +
            "PersonId {OtherId} ({Other}, {Category}) at {Sim:F2} - template SKIPPED " +
            "(fail-closed). Remove or fix the photo; an intentional exception can be " +
            "enrolled with the dashboard admin override.",
            fileName, personId, personName, hit.PersonId, hit.PersonName, hit.Category, hit.Similarity);

        try
        {
            _database.SaveAlert(new Alert
            {
                TimestampUtc = DateTime.UtcNow,
                AlertSource = "EnrollmentScreening",
                Message =
                    $"Enrollment photo '{fileName}' of '{personName}' (PersonId {personId}) " +
                    $"matches '{hit.PersonName}' (PersonId {hit.PersonId}, {hit.Category}) at " +
                    $"{hit.Similarity:F2}. The photo was NOT enrolled.",
                AlertLevel = hit.Category == PersonCategory.Blacklist ? "Critical" : "Warning",
                IsAcknowledged = false
            });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not persist the enrollment screening alert.");
        }
    }

    /// <summary>
    /// R2 gallery integrity audit: flags EXISTING cross-person duplicate
    /// identities (the same face enrolled under two PersonIds) - the root
    /// cause of margin fights and false Unknowns. Log + alert only; no
    /// template is removed, because both identities are already-accepted
    /// data an administrator must reconcile.
    /// </summary>
    private void RunCrossPersonAudit(List<GalleryTemplate> templates)
    {
        if (_options.EnrollmentScreeningThreshold <= 0 || templates.Count < 2)
            return;

        if (templates.Count > 5000)
        {
            _logger.LogInformation(
                "Gallery integrity audit skipped: {Count} templates exceed the pairwise cap.",
                templates.Count);
            return;
        }

        var conflicts = EnrollmentScreener.FindCrossPersonConflicts(
            templates
                .Select(t => (t.PersonId, t.PersonName, t.Category, t.Embedding))
                .ToList(),
            _options.EnrollmentScreeningThreshold);

        if (conflicts.Count == 0)
            return;

        if (_conflictAuditAlerted) return;
        foreach (var c in conflicts)
        {
            _logger.LogWarning(
                "GALLERY INTEGRITY: PersonId {AId} ({A}, {ACat}) and PersonId {BId} ({B}, {BCat}) " +
                "share a face at {Sim:F2} - likely the same person enrolled twice. " +
                "Keep one identity and remove the other's folder.",
                c.PersonAId, c.PersonAName, c.CategoryA,
                c.PersonBId, c.PersonBName, c.CategoryB, c.Similarity);
        }

        if (_conflictAuditAlerted)
            return;

        _conflictAuditAlerted = true;

        try
        {
            var top = conflicts[0];
            bool blacklist = conflicts.Any(c =>
                c.CategoryA == PersonCategory.Blacklist || c.CategoryB == PersonCategory.Blacklist);

            _database.SaveAlert(new Alert
            {
                TimestampUtc = DateTime.UtcNow,
                AlertSource = "EnrollmentScreening",
                Message =
                    $"Gallery integrity: {conflicts.Count} cross-person face conflict(s). Worst: " +
                    $"'{top.PersonAName}' (PersonId {top.PersonAId}) vs '{top.PersonBName}' " +
                    $"(PersonId {top.PersonBId}) at {top.Similarity:F2}. Reconcile the duplicate " +
                    "identities - see the VisionWorker log for the full list.",
                AlertLevel = blacklist ? "Critical" : "Warning",
                IsAcknowledged = false
            });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not persist the gallery integrity alert.");
        }
    }

    private static IEnumerable<(int PersonId, double Similarity)> ProjectSimilarities(
        List<GalleryTemplate> snapshot, float[] embedding)
    {
        foreach (var template in snapshot)
            yield return (template.PersonId, Dot(embedding, template.Embedding));
    }

    private List<EnrollmentDirectory> ResolveEnrollmentDirectories(
        string root,
        List<Person> persons,
        Dictionary<int, Person> personsById,
        Dictionary<string, List<Person>> personsByName)
    {
        var result = new List<EnrollmentDirectory>();
        var claimedPersonIds = new HashSet<int>();
        var raw = Directory.GetDirectories(root)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .Select(path => (Path: path, Info: EnrollmentFolderIdentity.Parse(Path.GetFileName(path))))
            .ToList();

        // Canonical PersonId folders always win over legacy name folders.
        foreach (var item in raw.Where(x => x.Info.IsCanonical))
        {
            int personId = item.Info.PersonId!.Value;

            if (!personsById.TryGetValue(personId, out var person))
            {
                _logger.LogError(
                    "Orphan enrollment folder ignored: {Dir} references missing PersonId {PersonId}.",
                    item.Path, personId);
                continue;
            }

            if (!claimedPersonIds.Add(personId))
            {
                if (_reportedInputIssues.Add("duplicate:" + personId))
                    _logger.LogError("Gallery integrity failure: duplicate canonical folder for PersonId {PersonId}; keep exactly one enrollment folder.", personId);
                throw new InvalidOperationException("Duplicate canonical enrollment identity.");
            }

            result.Add(new EnrollmentDirectory(item.Path, person, item.Info.Category, false));
        }

        foreach (var item in raw.Where(x => !x.Info.IsCanonical))
        {
            string legacyName = item.Info.DisplayName;
            if (string.IsNullOrWhiteSpace(legacyName))
            {
                _logger.LogWarning("Unnamed legacy enrollment folder ignored: {Dir}.", item.Path);
                continue;
            }

            Person? person = null;

            if (personsByName.TryGetValue(legacyName, out var matches))
            {
                if (matches.Count != 1)
                {
                    if (_reportedInputIssues.Add("ambiguous:" + legacyName))
                        _logger.LogError("Gallery integrity failure: ambiguous legacy enrollment identity. Use canonical PersonId folders.");
                    throw new InvalidOperationException("Ambiguous enrollment identity.");
                }

                person = matches[0];
            }
            else
            {
                _loadFailure = GalleryFailure.DatabaseUnavailable;
                person = CreatePersonForLegacyFolder(legacyName, persons);
                _loadFailure = GalleryFailure.IntegrityFailure;

                persons.Add(person);
                personsById[person.Id] = person;
                personsByName[person.Name] = new List<Person> { person };
            }

            if (claimedPersonIds.Contains(person.Id))
            {
                _logger.LogWarning(
                    "Legacy folder ignored because PersonId {PersonId} already has a canonical " +
                    "folder: {Dir}. Merge any missing photos manually, then remove the legacy folder.",
                    person.Id, item.Path);
                continue;
            }

            string migratedPath = TryMigrateLegacyDirectory(
                item.Path, root, person, item.Info.Category);

            claimedPersonIds.Add(person.Id);
            result.Add(new EnrollmentDirectory(
                migratedPath, person, item.Info.Category, true));
        }

        return result;
    }

    private Person CreatePersonForLegacyFolder(string name, IReadOnlyCollection<Person> persons)
    {
        try
        {
            string registrationNo = BuildLegacyRegistrationNo(name, persons);
            int id = _database.SavePerson(new Person
            {
                RegistrationNo = registrationNo,
                Name = name,
                PersonType = "Student",
                Status = "Active"
            });

            if (id <= 0)
            {
                throw new InvalidOperationException("Legacy enrollment person unavailable.");
            }

            _logger.LogWarning(
                "Legacy folder '{Name}' had no person record. Created PersonId {PersonId} " +
                "with registration number '{RegistrationNo}'. Review this record in People.",
                name, id, registrationNo);

            return _database.GetPersonById(id) ?? new Person
            {
                Id = id,
                RegistrationNo = registrationNo,
                Name = name,
                PersonType = "Student",
                Status = "Active"
            };
        }
        catch { throw new InvalidOperationException("Legacy enrollment person unavailable."); }
    }

    private static string BuildLegacyRegistrationNo(
        string name, IReadOnlyCollection<Person> persons)
    {
        if (!persons.Any(p => p.RegistrationNo.Equals(name, StringComparison.OrdinalIgnoreCase)))
            return name;

        string hash = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(name)))[..12];
        string baseValue = "LEGACY-" + hash;
        string candidate = baseValue;
        int suffix = 2;

        while (persons.Any(p => p.RegistrationNo.Equals(candidate, StringComparison.OrdinalIgnoreCase)))
            candidate = baseValue + "-" + suffix++;

        return candidate;
    }

    private string TryMigrateLegacyDirectory(
        string legacyPath, string root, Person person, string category)
    {
        string canonicalPath = Path.Combine(
            root, EnrollmentFolderIdentity.Build(person.Id, person.Name, category));

        if (string.Equals(legacyPath, canonicalPath, StringComparison.OrdinalIgnoreCase))
            return legacyPath;

        try
        {
            if (Directory.Exists(canonicalPath))
            {
                _logger.LogWarning(
                    "Canonical enrollment directory already exists; leaving legacy path unchanged: {Dir}.",
                    legacyPath);
                return legacyPath;
            }

            Directory.Move(legacyPath, canonicalPath);
            _logger.LogInformation(
                "Migrated legacy enrollment folder '{Legacy}' -> '{Canonical}' for PersonId {PersonId}.",
                legacyPath, canonicalPath, person.Id);
            return canonicalPath;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Could not rename legacy enrollment folder {Dir}; it remains usable through " +
                "the in-memory PersonId mapping for this load.",
                legacyPath);
            return legacyPath;
        }
    }

    private int PruneStaleEmbeddings(
        Dictionary<(int ProfileId, string SourceKey), List<FaceEmbedding>> cache,
        HashSet<int> liveRowIds)
    {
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
                catch { throw new InvalidOperationException("Embedding cache prune failed."); }
            }
        }

        return pruned;
    }

    private void SyncWatchlists(Dictionary<int, string> scannedCategories)
    {
        try
        {
            var watchlists = _database.GetWatchlists()
                .ToDictionary(w => w.Name, w => w, StringComparer.OrdinalIgnoreCase);

            if (!watchlists.TryGetValue("VIP", out var vip) ||
                !watchlists.TryGetValue("Blacklist", out var blacklist))
            {
                _loadFailure = GalleryFailure.IntegrityFailure;
                throw new InvalidOperationException("Required watchlists unavailable.");
            }

            var current = new Dictionary<int, string>();

            foreach (var entry in _database.GetWatchlistEntries(vip.Id))
                current[entry.PersonId] = PersonCategory.Vip;

            foreach (var entry in _database.GetWatchlistEntries(blacklist.Id))
                current[entry.PersonId] = PersonCategory.Blacklist;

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
                        Notes = "Synced from PersonId enrollment folder suffix"
                    });
                }
            }

            foreach (var personId in current.Keys.Where(id => !scannedCategories.ContainsKey(id)))
                _database.DeleteWatchlistEntriesForPerson(personId);
        }
        catch { throw new InvalidOperationException("Watchlist synchronization unavailable."); }
    }

    private int EnsureDefaultProfile(int personId)
    {
        try
        {
            var profiles = _database.GetFaceProfiles(personId).ToList();
            var existing = profiles.FirstOrDefault(p => p.IsDefault) ?? profiles.FirstOrDefault();

            if (existing != null)
                return existing.Id;

            return _database.SaveFaceProfile(new FaceProfile
            {
                PersonId = personId,
                EnrollQualityScore = 1.0,
                IsDefault = true
            });
        }
        catch { throw new InvalidOperationException("Face profile unavailable."); }
    }

    private float[]? TryEmbed(string imagePath)
    {
        try
        {
            byte[] bytes = File.ReadAllBytes(imagePath);
            var faces = _detector.Detect(bytes);

            if (faces.Length == 0)
            {
                // Report the safe relative identifier in the caller.
                return null;
            }

            if (_options.EnrollmentRequireSingleFace && faces.Length != 1)
            {
                // Report the safe relative identifier in the caller.
                return null;
            }

            var face = faces
                .OrderByDescending(f => (long)f.Box.Width * f.Box.Height)
                .First();

            byte[] aligned = _aligner.AlignAndCrop(bytes, face);
            if (aligned.Length == 0)
                throw new InvalidOperationException("Enrollment alignment failed.");
            var embedding = _embedder.GetEmbedding(aligned);
            if (!FaceEmbeddingValidation.IsValid(embedding, _embedder.EmbeddingDimensions))
                throw new InvalidOperationException("Enrollment embedding failed.");
            return embedding;
        }
        catch (InvalidFaceInputException) { throw; }
        catch (FaceModelUnavailableException) { throw; }
        catch (IOException) { throw; }
        catch (UnauthorizedAccessException) { throw; }
        catch { throw new InvalidOperationException("Enrollment inference unavailable."); }
    }

    /// <summary>REC-1 R3: copies of the current templates (the offline harness re-scores with them).</summary>
    public IReadOnlyList<GalleryTemplateVector> GetTemplateSnapshot() =>
        _snapshot.Templates.Select(t => new GalleryTemplateVector(t.PersonId, (float[])t.Embedding.Clone())).ToList();

    /// <summary>The similarity Match() uses (the dot product), for the offline harness.</summary>
    public static double Similarity(float[] a, float[] b) => Dot(a, b);

    private static double Dot(float[] a, float[] b)
    {
        double sum = 0;
        int length = Math.Min(a.Length, b.Length);

        for (int i = 0; i < length; i++)
            sum += (double)a[i] * b[i];

        return sum;
    }
}
