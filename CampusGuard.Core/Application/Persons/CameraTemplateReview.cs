using System.Globalization;
using System.Security.Cryptography;
using CampusGuard.Core.Configuration;
using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;

namespace CampusGuard.Core.Application.Persons;

// ---------------------------------------------------------------------------
// REC-1 R2: enrollment from the deployment camera. A face from a Camera
// Matches or Unknown Persons event can become one more template of a person,
// so the gallery holds that person as the gate camera really sees them.
//
// The evaluator (Infrastructure, needs the face models) measures the face and
// compares it with the cached gallery; CameraTemplateReview (here, no models)
// makes every decision from those numbers:
//
//   quality gate ........ face size, sharpness, detection score, pose
//   block, no override .. similarity to a DIFFERENT person >= the threshold
//   needs confirmation .. similarity to the person's OWN templates < it
//   cap ................. N camera templates per person; a better one
//                         replaces the weakest, photos are never replaced
// ---------------------------------------------------------------------------

/// <summary>The best-matching template of a different person.</summary>
public sealed record CameraTemplateOtherMatch(int PersonId, string PersonName, string Category, double Similarity);

/// <summary>
/// What the face models found in one evidence image. TemplateBytes are the
/// exact bytes the detector accepted (the stored image, or its enlarged copy
/// when only that was detectable): saving those bytes means the Worker's
/// gallery sees the same single face the dashboard measured.
/// </summary>
public sealed record CameraTemplateEvaluation(
    bool Available,
    string? UnavailableReason = null,
    string? ProblemCode = null,
    string? ProblemMessage = null,
    byte[]? TemplateBytes = null,
    CameraTemplateMeasurement? Measurement = null,
    int OwnTemplateCount = 0,
    double BestOwnSimilarity = 0,
    CameraTemplateOtherMatch? BestOther = null);

/// <summary>Implemented in Infrastructure by the enrollment screening service.</summary>
public interface ICameraTemplateEvaluator
{
    /// <summary>
    /// Measures the face and compares it with <paramref name="galleryTemplates"/>
    /// only: the cached templates the caller has just confirmed to be current
    /// (GalleryScreeningData). The evaluator never reads the cache itself.
    /// </summary>
    CameraTemplateEvaluation Evaluate(byte[] imageBytes, int personId, IReadOnlyList<FaceEmbedding> galleryTemplates);
}

public enum CameraTemplateOutcome
{
    /// <summary>May be added as it is.</summary>
    Accepted,

    /// <summary>May be added only after the administrator confirms the identity.</summary>
    NeedsConfirmation,

    /// <summary>Refused; nothing an administrator can confirm changes that.</summary>
    Rejected
}

public static class CameraTemplateCodes
{
    public const string Ok = "Ok";
    public const string MismatchWarning = "MismatchWarning";
    public const string NoOwnTemplate = "NoOwnTemplate";
    public const string PersonNotFound = "PersonNotFound";
    public const string SourceNotFound = "SourceNotFound";
    public const string SimulatedEvent = "SimulatedEvent";
    public const string EvidenceExpired = "EvidenceExpired";
    public const string NoEvidence = "NoEvidence";
    public const string EvidenceMissing = "EvidenceMissing";
    public const string ScreeningUnavailable = "ScreeningUnavailable";
    public const string GalleryUpdating = "GalleryUpdating";
    public const string EnrollFolderNotConverted = "EnrollFolderNotConverted";
    public const string EnrollFolderDuplicate = "EnrollFolderDuplicate";
    public const string EnrollFileUnreadable = "EnrollFileUnreadable";
    public const string EnrollFolderUnavailable = "EnrollFolderUnavailable";
    public const string QualityRejected = "QualityRejected";
    public const string MatchesOtherPerson = "MatchesOtherPerson";
    public const string AlreadyTemplate = "AlreadyTemplate";
    public const string CapReached = "CapReached";
}

/// <summary>R2b: what the dialog says when the screening data is not current.</summary>
public static class CameraTemplateScreeningMessages
{
    public const string GalleryUpdatingMessage =
        "The gallery is still updating. Try again in a minute. If this stays, check that the VisionWorker is running.";

    /// <summary>
    /// R2b: the refusal names its real cause. Only "the Worker has not caught up"
    /// says "still updating"; a folder or file someone must fix is named (the
    /// dialog is for administrators only; the audit records the code alone).
    /// </summary>
    public static (string Code, string Message) NotCurrent(GalleryScreeningData screening) => screening.Reason switch
    {
        GalleryScreeningData.NoCompletedLoad or GalleryScreeningData.Changed =>
            (CameraTemplateCodes.GalleryUpdating, GalleryUpdatingMessage),
        GalleryScreeningData.FolderNotConverted => (CameraTemplateCodes.EnrollFolderNotConverted,
            $"The Enroll folder \"{screening.Subject}\" is not a PersonId folder and the VisionWorker has not converted it, so no face can be screened. Check the VisionWorker log for this folder, then rename, merge or remove it."),
        GalleryScreeningData.DuplicateFolders => (CameraTemplateCodes.EnrollFolderDuplicate,
            $"Two Enroll folders belong to the same person ({screening.Subject}), so the gallery cannot load. Keep one folder and move the photos into it."),
        GalleryScreeningData.FileUnreadable => (CameraTemplateCodes.EnrollFileUnreadable,
            $"The Enroll photo \"{screening.Subject}\" cannot be read, so no face can be screened. Close any program that has it open, then try again."),
        GalleryScreeningData.EnrollRootUnavailable => (CameraTemplateCodes.EnrollFolderUnavailable,
            "The dashboard cannot open the Enroll folder, so no face can be screened. Check the Enroll path in the dashboard configuration."),
        _ => (CameraTemplateCodes.ScreeningUnavailable,
            "The database could not be read, so no face can be screened. Try again.")
    };
}

/// <summary>The camera template a better candidate would replace at the cap.</summary>
public sealed record CameraTemplateReplacement(int TemplateSourceId, string FileName, double QualityScore, DateTime AddedUtc);

/// <summary>Everything the dialog shows: the decision, its reason and the numbers behind it.</summary>
public sealed record CameraTemplateAssessment(
    CameraTemplateOutcome Outcome,
    string Code,
    string Message,
    int PersonId,
    string PersonName,
    string SourceKind,
    int SourceId,
    string CameraName,
    TemplateQualityResult? Quality,
    int OwnTemplateCount,
    double? BestOwnSimilarity,
    CameraTemplateOtherMatch? BestOther,
    double SimilarityThreshold,
    int CameraTemplateCount,
    int CameraTemplateCap,
    CameraTemplateReplacement? WouldReplace);

internal sealed record CameraTemplateReviewed(
    CameraTemplateAssessment Assessment,
    Person? Person = null,
    byte[]? TemplateBytes = null,
    string? FileSha256 = null,
    int? CameraId = null,
    FaceTemplateSource? Replace = null);

/// <summary>
/// The shared decision for the preview and the add command. Reads only; the
/// command re-runs it and never trusts an earlier preview.
/// </summary>
internal sealed class CameraTemplateReview
{
    internal static readonly string[] ImageExtensions = { ".jpg", ".jpeg", ".png", ".bmp" };
    private const int MaxEvidenceBytes = 20 * 1024 * 1024;

    private readonly IFaceDatabase _database;
    private readonly ICameraTemplateEvaluator _evaluator;
    private readonly RecognitionOptions _options;

    public CameraTemplateReview(
        IFaceDatabase database, ICameraTemplateEvaluator evaluator, RecognitionOptions options)
    {
        _database = database;
        _evaluator = evaluator;
        _options = options;
    }

    public CameraTemplateReviewed Review(
        string? sourceKind, int sourceId, int personId, string? snapshotsPath, string? enrollPath)
    {
        string kind = (sourceKind ?? "").Trim();
        double threshold = _options.CameraTemplateSimilarityThreshold;
        int cap = Math.Max(1, _options.CameraTemplateMaxPerPerson);

        var person = personId > 0 ? _database.GetPersonById(personId) : null;
        var blank = new CameraTemplateAssessment(
            CameraTemplateOutcome.Rejected, CameraTemplateCodes.PersonNotFound, "The person record was not found.",
            personId, person?.Name ?? "", kind, sourceId, "", null, 0, null, null, threshold, 0, cap, null);

        if (person == null)
            return new(blank);

        // ---- the event and its evidence file -------------------------------
        string? file;
        string cameraName;
        DateTime? expiredUtc;

        if (kind == FaceTemplateSourceKinds.AccessLog)
        {
            var log = sourceId > 0 ? _database.GetAccessLogById(sourceId) : null;
            if (log == null)
                return Reject(blank, person, CameraTemplateCodes.SourceNotFound, "The camera event was not found.");
            if (log.IsSimulated)
                return Reject(blank, person, CameraTemplateCodes.SimulatedEvent,
                    "A simulated event has no camera face; it cannot become a template.");

            file = log.SnapshotFile;
            cameraName = log.CameraId ?? "";
            expiredUtc = log.EvidenceExpiredUtc;
        }
        else if (kind == FaceTemplateSourceKinds.Unknown)
        {
            var unknown = sourceId > 0 ? _database.GetUnknownPersonById(sourceId) : null;
            if (unknown == null)
                return Reject(blank, person, CameraTemplateCodes.SourceNotFound, "The unknown-face record was not found.");

            file = unknown.BestSnapshotFile;
            cameraName = unknown.CameraId ?? "";
            expiredUtc = unknown.EvidenceExpiredUtc;
        }
        else
        {
            return Reject(blank, person, CameraTemplateCodes.SourceNotFound, "The source of this face is not a camera event.");
        }

        blank = blank with { CameraName = cameraName };

        if (string.IsNullOrWhiteSpace(file))
        {
            return expiredUtc != null
                ? Reject(blank, person, CameraTemplateCodes.EvidenceExpired,
                    "The snapshot of this event was removed by retention; choose a newer event.")
                : Reject(blank, person, CameraTemplateCodes.NoEvidence,
                    "This event has no saved snapshot.");
        }

        byte[]? evidence = ReadEvidence(snapshotsPath, file);
        if (evidence == null)
            return Reject(blank, person, CameraTemplateCodes.EvidenceMissing,
                "The snapshot file of this event could not be read.");

        // ---- the screening data must be current (R2a.1, fail closed) --------
        // The cached templates are the Worker's work. Until its last completed
        // load matches the Enroll folder and the cache as they are now, a new
        // or changed photo may be missing from them, and the block against a
        // different person could miss it.
        var screening = GalleryScreeningData.Read(_database, enrollPath);
        if (!screening.IsCurrent)
        {
            var (code, message) = CameraTemplateScreeningMessages.NotCurrent(screening);
            return Reject(blank, person, code, message);
        }

        // ---- the face ------------------------------------------------------
        CameraTemplateEvaluation evaluation;
        try
        {
            evaluation = _evaluator.Evaluate(evidence, personId, screening.Templates);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            evaluation = new CameraTemplateEvaluation(false, "Face screening failed in the dashboard process.");
        }

        if (!evaluation.Available)
            return Reject(blank, person, CameraTemplateCodes.ScreeningUnavailable,
                "Face screening is unavailable, so nothing was added. " +
                (evaluation.UnavailableReason ?? "Verify the face models and try again."));

        if (evaluation.ProblemCode != null || evaluation.Measurement == null ||
            evaluation.TemplateBytes == null || evaluation.TemplateBytes.Length == 0)
            return Reject(blank, person, evaluation.ProblemCode ?? CameraTemplateCodes.QualityRejected,
                Sentence(evaluation.ProblemMessage ?? "no usable face was found in the snapshot"));

        var quality = CameraTemplateQuality.Assess(
            evaluation.Measurement, CameraTemplateQualityLimits.From(_options));
        var measured = blank with
        {
            Quality = quality,
            OwnTemplateCount = evaluation.OwnTemplateCount,
            BestOwnSimilarity = evaluation.OwnTemplateCount > 0 ? evaluation.BestOwnSimilarity : null,
            BestOther = evaluation.BestOther
        };

        if (!quality.IsAcceptable)
        {
            string more = quality.Issues.Count > 1
                ? Text($" (+{quality.Issues.Count - 1} more)")
                : "";
            return Reject(measured, person, CameraTemplateCodes.QualityRejected,
                Sentence(quality.Issues[0].Message) + more);
        }

        // ---- a different person: blocked, no override ----------------------
        if (evaluation.BestOther is { } other && other.Similarity >= threshold)
            return Reject(measured, person, CameraTemplateCodes.MatchesOtherPerson, Text(
                $"This face matches a different person ({other.PersonName}, PersonId {other.PersonId}) at {other.Similarity:F2}; the limit is {threshold:F2}. It cannot be added."));

        // ---- already a template, and the cap -------------------------------
        string sha = Convert.ToHexString(SHA256.HashData(evaluation.TemplateBytes));
        string? folder = FindFolder(enrollPath, personId);
        var active = ActiveSources(_database, personId, folder);

        if (active.Any(row => string.Equals(row.FileSha256, sha, StringComparison.OrdinalIgnoreCase)) ||
            active.Any(row => row.Origin == FaceTemplateOrigins.Camera &&
                              row.SourceEventKind == kind && row.SourceEventId == sourceId) ||
            FolderHoldsBytes(folder, sha))
            return Reject(measured, person, CameraTemplateCodes.AlreadyTemplate,
                "This face is already a template of this person.");

        var cameraTemplates = active.Where(row => row.Origin == FaceTemplateOrigins.Camera).ToList();
        measured = measured with { CameraTemplateCount = cameraTemplates.Count };
        FaceTemplateSource? replace = null;

        if (cameraTemplates.Count >= cap)
        {
            var weakest = cameraTemplates
                .OrderBy(row => row.QualityScore ?? 0)
                .ThenBy(row => row.AddedUtc)
                .ThenBy(row => row.Id)
                .First();
            double weakestScore = weakest.QualityScore ?? 0;

            if (quality.Score <= weakestScore)
                return Reject(measured, person, CameraTemplateCodes.CapReached, Text(
                    $"This person already has {cameraTemplates.Count} camera templates (the limit is {cap}) and this one (quality {quality.Score:F1}) is not better than the weakest ({weakestScore:F1})."));

            replace = weakest;
            measured = measured with
            {
                WouldReplace = new CameraTemplateReplacement(
                    weakest.Id, Path.GetFileName(weakest.SourceKey), weakestScore, weakest.AddedUtc)
            };
        }

        int? cameraId = ResolveCameraId(cameraName);

        // ---- the person's own templates: a warning that needs a yes --------
        if (evaluation.OwnTemplateCount <= 0)
            return new(measured with
            {
                Outcome = CameraTemplateOutcome.NeedsConfirmation,
                Code = CameraTemplateCodes.NoOwnTemplate,
                Message = "This person has no loaded template to compare with. Confirm that this face is this person."
            }, person, evaluation.TemplateBytes, sha, cameraId, replace);

        if (evaluation.BestOwnSimilarity < threshold)
            return new(measured with
            {
                Outcome = CameraTemplateOutcome.NeedsConfirmation,
                Code = CameraTemplateCodes.MismatchWarning,
                Message = Text(
                    $"This face does not look like this person's own templates (best similarity {evaluation.BestOwnSimilarity:F2}; {threshold:F2} or more is expected). Confirm that this face is this person.")
            }, person, evaluation.TemplateBytes, sha, cameraId, replace);

        return new(measured with
        {
            Outcome = CameraTemplateOutcome.Accepted,
            Code = CameraTemplateCodes.Ok,
            Message = replace == null
                ? "This face can be added as a camera template."
                : "This face can be added; it replaces the weakest camera template."
        }, person, evaluation.TemplateBytes, sha, cameraId, replace);
    }

    /// <summary>
    /// The person's recorded templates whose file is still in the Enroll
    /// folder. A row whose file is gone no longer counts for anything.
    /// </summary>
    internal static List<FaceTemplateSource> ActiveSources(IFaceDatabase database, int personId, string? folder)
    {
        if (folder == null)
            return new List<FaceTemplateSource>();

        return database.GetFaceTemplateSources(personId)
            .Where(row => !row.IsRemoved)
            .Where(row =>
            {
                string name = Path.GetFileName(row.SourceKey ?? "");
                return name.Length > 0 && File.Exists(Path.Combine(folder, name));
            })
            .ToList();
    }

    internal static string? FindFolder(string? enrollPath, int personId)
    {
        if (string.IsNullOrWhiteSpace(enrollPath))
            return null;

        try { return EnrollmentFolderIdentity.FindDirectory(enrollPath, personId); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    internal static IEnumerable<string> TemplateFiles(string folder) =>
        Directory.GetFiles(folder)
            .Where(path => ImageExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase);

    /// <summary>Blacklist wins, as everywhere else; used only to name a NEW Enroll folder.</summary>
    internal static string CategoryOf(IFaceDatabase database, int personId)
    {
        var lists = database.GetWatchlists().ToList();

        bool OnList(string name) => lists
            .Where(list => string.Equals(list.Name, name, StringComparison.OrdinalIgnoreCase))
            .Any(list => database.GetWatchlistEntries(list.Id).Any(entry => entry.PersonId == personId));

        if (OnList("Blacklist")) return PersonCategory.Blacklist;
        if (OnList("VIP")) return PersonCategory.Vip;
        return PersonCategory.Normal;
    }

    private static bool FolderHoldsBytes(string? folder, string sha)
    {
        if (folder == null)
            return false;

        try
        {
            foreach (string path in TemplateFiles(folder))
            {
                if (string.Equals(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))), sha,
                        StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A file that cannot be read cannot be compared; the recorded hashes were checked above.
        }

        return false;
    }

    private static byte[]? ReadEvidence(string? snapshotsPath, string file)
    {
        string name = Path.GetFileName(file.Trim());

        // The database holds a bare file name; anything else is not ours to open.
        if (string.IsNullOrWhiteSpace(snapshotsPath) || name.Length == 0 ||
            !string.Equals(name, file.Trim(), StringComparison.Ordinal) || name.Contains("..", StringComparison.Ordinal) ||
            !ImageExtensions.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase))
            return null;

        try
        {
            string path = Path.Combine(snapshotsPath, name);
            var info = new FileInfo(path);
            if (!info.Exists || info.Length == 0 || info.Length > MaxEvidenceBytes)
                return null;

            return File.ReadAllBytes(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private int? ResolveCameraId(string cameraName)
    {
        if (string.IsNullOrWhiteSpace(cameraName))
            return null;

        try
        {
            return _database.GetCameras()
                .FirstOrDefault(camera => string.Equals(camera.Name, cameraName, StringComparison.OrdinalIgnoreCase))?.Id;
        }
        catch
        {
            return null; // the name is recorded either way
        }
    }

    private static CameraTemplateReviewed Reject(
        CameraTemplateAssessment basis, Person person, string code, string message) =>
        new(basis with { Outcome = CameraTemplateOutcome.Rejected, Code = code, Message = message }, person);

    private static string Sentence(string text)
    {
        string value = (text ?? "").Trim();
        if (value.Length == 0)
            return value;

        value = char.ToUpperInvariant(value[0]) + value[1..];
        return value.EndsWith('.') ? value : value + ".";
    }

    private static string Text(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
