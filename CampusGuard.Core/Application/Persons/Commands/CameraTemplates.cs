using System.Globalization;
using System.Security.Cryptography;
using CampusGuard.Core.Application.Audit;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Unknowns;
using CampusGuard.Core.Application.Users;
using CampusGuard.Core.Configuration;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;

namespace CampusGuard.Core.Application.Persons.Commands;

// ---------------------------------------------------------------------------
// REC-1 R2a: the server side of "add this camera face as a template".
// All three requests sit behind ONE permission, AccessControl
// .CameraTemplateManager (Admin today, for every person): an operator could
// otherwise add someone else's face to a person's identity. Paths come from
// the host (the dashboard's snapshot and Enroll folders); the evidence file
// itself is always taken from the event's own database row, never from the
// caller.
// ---------------------------------------------------------------------------

/// <summary>
/// What would happen if this event's face were added to this person: the
/// quality score, every reason for a refusal, the screening result and the
/// similarity to the person's own templates. Writes and audits nothing.
/// </summary>
[RequiresRole(AccessControl.CameraTemplateManager)]
public record PreviewCameraTemplateQuery(
    string SourceKind,
    int SourceId,
    int PersonId,
    string SnapshotsPath,
    string EnrollPath
) : IRequest<CameraTemplateAssessment>, IAuthorizedRequest;

/// <summary>
/// Adds the face of a Camera Matches (<see cref="FaceTemplateSourceKinds.AccessLog"/>)
/// or Unknown Persons (<see cref="FaceTemplateSourceKinds.Unknown"/>) event to a
/// person as one more template. ConfirmMismatch answers the "does not look
/// like this person's own templates" warning; nothing answers a block.
/// </summary>
[RequiresRole(AccessControl.CameraTemplateManager)]
public record AddCameraTemplateCommand(
    string SourceKind,
    int SourceId,
    int PersonId,
    string SnapshotsPath,
    string EnrollPath,
    bool ConfirmMismatch = false,
    string? PerformedBy = null
) : IRequest<CameraTemplateResult>, IAuthorizedRequest;

/// <summary>
/// Added = the template file is in the person's Enroll folder; the Worker's
/// folder watcher loads it within seconds, no restart. Not added = the
/// assessment says why (refused, or a confirmation is still needed).
/// </summary>
public sealed record CameraTemplateResult(
    bool Added,
    CameraTemplateAssessment Assessment,
    int? TemplateSourceId = null,
    string? FileName = null,
    int? ReplacedTemplateSourceId = null,
    string? Warning = null);

/// <summary>
/// Removes one camera template: the file leaves the Enroll folder (the Worker
/// drops it from the gallery on the folder event, no restart) and its record
/// is kept, marked removed. Photo templates are not removed here.
/// </summary>
[RequiresRole(AccessControl.CameraTemplateManager)]
public record RemoveCameraTemplateCommand(
    int TemplateSourceId,
    string EnrollPath,
    string? PerformedBy = null,
    string Reason = ""
) : IRequest<bool>, IAuthorizedRequest;

/// <summary>One template file of a person, with its recorded origin.</summary>
public sealed record PersonFaceTemplateDto(
    string FileName,
    string Origin,
    int? TemplateSourceId,
    int? CameraId,
    string CameraName,
    string SourceEventKind,
    int? SourceEventId,
    double? QualityScore,
    int? FaceSizePx,
    string AddedBy,
    DateTime? AddedUtc)
{
    /// <summary>A file added before origins were recorded, or outside the dashboard.</summary>
    public const string OriginNotRecorded = "NotRecorded";

    public bool IsCameraTemplate => Origin == FaceTemplateOrigins.Camera && TemplateSourceId != null;
}

/// <summary>
/// The template files in a person's Enroll folder with where each came from.
/// A file without a matching record is listed as "NotRecorded" (never guessed).
/// </summary>
public record GetPersonFaceTemplatesQuery(int PersonId, string EnrollPath, UserScope? Scope = null)
    : IRequest<List<PersonFaceTemplateDto>>;

public class PreviewCameraTemplateQueryHandler : IRequestHandler<PreviewCameraTemplateQuery, CameraTemplateAssessment>
{
    private readonly CameraTemplateReview _review;

    public PreviewCameraTemplateQueryHandler(
        IFaceDatabase database, ICameraTemplateEvaluator evaluator, RecognitionOptions options)
    {
        _review = new CameraTemplateReview(database, evaluator, options);
    }

    public Task<CameraTemplateAssessment> Handle(PreviewCameraTemplateQuery request, CancellationToken cancellationToken) =>
        Task.FromResult(_review.Review(
            request.SourceKind, request.SourceId, request.PersonId,
            request.SnapshotsPath, request.EnrollPath).Assessment);
}

public class AddCameraTemplateCommandHandler : IRequestHandler<AddCameraTemplateCommand, CameraTemplateResult>
{
    private readonly IFaceDatabase _database;
    private readonly CameraTemplateReview _review;

    public AddCameraTemplateCommandHandler(
        IFaceDatabase database, ICameraTemplateEvaluator evaluator, RecognitionOptions options)
    {
        _database = database;
        _review = new CameraTemplateReview(database, evaluator, options);
    }

    public Task<CameraTemplateResult> Handle(AddCameraTemplateCommand request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.EnrollPath))
            throw new ArgumentException("The Enroll folder is not configured.", nameof(request.EnrollPath));

        // Never trust an earlier preview: the decision is made again, now.
        var reviewed = _review.Review(
            request.SourceKind, request.SourceId, request.PersonId,
            request.SnapshotsPath, request.EnrollPath);
        var assessment = reviewed.Assessment;
        string by = string.IsNullOrWhiteSpace(request.PerformedBy) ? "system" : request.PerformedBy.Trim();

        if (assessment.Outcome == CameraTemplateOutcome.Rejected)
        {
            Audit(by, AuditActions.CameraTemplateRejected, assessment,
                $"reason={assessment.Code}; {Numbers(assessment)}");
            return Task.FromResult(new CameraTemplateResult(false, assessment));
        }

        bool confirmed = assessment.Outcome == CameraTemplateOutcome.NeedsConfirmation;
        if (confirmed && !request.ConfirmMismatch)
            return Task.FromResult(new CameraTemplateResult(false, assessment)); // a question, not a refusal

        var person = reviewed.Person!;
        byte[] bytes = reviewed.TemplateBytes!;
        DateTime now = DateTime.UtcNow;

        string folder = EnrollmentFolderIdentity.ResolveDirectoryForWrite(
            request.EnrollPath, person.Id, person.Name, CameraTemplateReview.CategoryOf(_database, person.Id));
        string fileName = NewFileName(folder, person.Id, now);
        string path = Path.Combine(folder, fileName);

        // Written under a name the gallery ignores, then renamed: the Worker's
        // folder watcher only ever sees a complete image.
        string partial = path + ".part";
        try
        {
            File.WriteAllBytes(partial, bytes);
            File.Move(partial, path);
        }
        catch
        {
            TryDelete(partial);
            throw;
        }

        var quality = assessment.Quality!;
        int id;
        try
        {
            id = _database.SaveFaceTemplateSource(new FaceTemplateSource
            {
                PersonId = person.Id,
                SourceKey = EnrollmentFolderIdentity.StableSourceKey(person.Id, fileName),
                FileSha256 = reviewed.FileSha256!,
                Origin = FaceTemplateOrigins.Camera,
                CameraId = reviewed.CameraId,
                CameraName = assessment.CameraName,
                SourceEventKind = assessment.SourceKind,
                SourceEventId = assessment.SourceId,
                QualityScore = quality.Score,
                FaceSizePx = quality.FaceSizePx,
                Sharpness = quality.Sharpness,
                DetectionScore = quality.DetectionScore,
                AddedBy = by,
                AddedUtc = now
            });
        }
        catch
        {
            TryDelete(path);
            throw;
        }

        if (id <= 0)
        {
            TryDelete(path);
            throw new InvalidOperationException(
                "The database is unavailable - the camera template was NOT added.");
        }

        // The weakest camera template goes only after the new one is safely in.
        int? replacedId = null;
        string? warning = null;
        string replacedText = "";

        if (reviewed.Replace is { } old)
        {
            string oldName = Path.GetFileName(old.SourceKey);
            if (TryDelete(Path.Combine(folder, oldName)) &&
                _database.MarkFaceTemplateSourceRemoved(old.Id, by, "ReplacedByBetterTemplate", now))
            {
                replacedId = old.Id;
                replacedText = Text($"; replaced=#{old.Id} {old.SourceKey} quality={old.QualityScore ?? 0:F1}");
            }
            else
            {
                warning = "The new template was added, but the weakest camera template could not be removed. " +
                          "Remove it from the person page.";
                replacedText = Text($"; replaceFailed=#{old.Id}");
            }
        }

        Audit(by, replacedId != null ? AuditActions.CameraTemplateReplaced : AuditActions.CameraTemplateAdded, assessment,
            Text($"template=#{id} {EnrollmentFolderIdentity.StableSourceKey(person.Id, fileName)}; ") +
            Numbers(assessment) +
            (confirmed ? Text($"; confirmed={assessment.Code}") : "") +
            replacedText);

        if (assessment.SourceKind == FaceTemplateSourceKinds.Unknown)
            MarkUnknownEnrolled(assessment.SourceId, person.Id, by);

        return Task.FromResult(new CameraTemplateResult(true, assessment, id, fileName, replacedId, warning));
    }

    /// <summary>The unknown is now a known person's face; best effort, the template is already in.</summary>
    private void MarkUnknownEnrolled(int unknownId, int personId, string by)
    {
        try
        {
            var record = _database.GetUnknownPersonById(unknownId);
            if (record == null || !UnknownLifecycle.CanMarkEnrolled(record.Status))
                return;

            record.Status = UnknownLifecycle.Enrolled;
            record.EnrolledPersonId = personId;
            record.ReviewedBy = by;
            record.ReviewedUtc = DateTime.UtcNow;

            if (_database.SaveUnknownPerson(record) > 0)
            {
                _database.SaveAuditEntry(new AuditEntry
                {
                    Username = by,
                    Action = "UnknownEnrolled",
                    Target = $"unknown#{record.Id}",
                    Details = $"camera={record.CameraId}, snapshot={record.BestSnapshotFile}, personId={personId}, cameraTemplate=true"
                });
            }
        }
        catch
        {
            // The review state is a convenience; the audited template stands.
        }
    }

    private void Audit(string by, string action, CameraTemplateAssessment assessment, string details)
    {
        _database.SaveAuditEntry(new AuditEntry
        {
            Username = by,
            Action = action,
            Target = string.IsNullOrEmpty(assessment.PersonName)
                ? $"PersonId {assessment.PersonId}"
                : $"PersonId {assessment.PersonId}: {assessment.PersonName}",
            Details = details
        });
    }

    /// <summary>Numbers only: ids, scores and the camera name. Never a file path.</summary>
    private static string Numbers(CameraTemplateAssessment a)
    {
        var parts = new List<string>
        {
            Text($"source={a.SourceKind}#{a.SourceId}"),
            $"camera={a.CameraName}"
        };

        if (a.Quality is { } q)
            parts.Add(Text($"quality={q.Score:F1}; face={q.FaceSizePx}px; sharpness={q.Sharpness:F0}; detection={q.DetectionScore:F2}"));
        if (a.Quality is { Issues.Count: > 0 } rejected)
            parts.Add("issues=" + string.Join(",", rejected.Issues.Select(issue => issue.Code)));
        if (a.BestOwnSimilarity is double own)
            parts.Add(Text($"bestOwn={own:F2} of {a.OwnTemplateCount}"));
        else
            parts.Add("bestOwn=none");
        if (a.BestOther is { } other)
            parts.Add(Text($"bestOther={other.Similarity:F2} PersonId {other.PersonId}"));
        parts.Add(Text($"threshold={a.SimilarityThreshold:F2}"));

        return string.Join("; ", parts);
    }

    private static string NewFileName(string folder, int personId, DateTime utc)
    {
        string stem = Text($"person_{personId}_cam_{utc:yyyyMMdd'T'HHmmssfff}");
        string name = stem + ".jpg";

        for (int n = 2; File.Exists(Path.Combine(folder, name)); n++)
            name = Text($"{stem}_{n}.jpg");

        return name;
    }

    internal static bool TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string Text(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}

public class RemoveCameraTemplateCommandHandler : IRequestHandler<RemoveCameraTemplateCommand, bool>
{
    private readonly IFaceDatabase _database;

    public RemoveCameraTemplateCommandHandler(IFaceDatabase database)
    {
        _database = database;
    }

    public Task<bool> Handle(RemoveCameraTemplateCommand request, CancellationToken cancellationToken)
    {
        var row = request.TemplateSourceId > 0
            ? _database.GetFaceTemplateSourceById(request.TemplateSourceId)
            : null;

        if (row == null)
            throw new ArgumentException("The template record was not found.");
        if (row.Origin != FaceTemplateOrigins.Camera)
            throw new ArgumentException("Only camera templates are removed here; photo templates stay.");
        if (row.IsRemoved)
            throw new ArgumentException("This camera template was already removed.");

        string by = string.IsNullOrWhiteSpace(request.PerformedBy) ? "system" : request.PerformedBy.Trim();
        string fileName = Path.GetFileName(row.SourceKey ?? "");
        string? folder = CameraTemplateReview.FindFolder(request.EnrollPath, row.PersonId);
        bool fileWasThere = folder != null && fileName.Length > 0 && File.Exists(Path.Combine(folder, fileName));

        // The file first: while it exists the Worker keeps matching against it.
        if (fileWasThere && !AddCameraTemplateCommandHandler.TryDelete(Path.Combine(folder!, fileName)))
            throw new InvalidOperationException(
                "The template file is in use and could not be deleted. Nothing was changed; try again.");

        if (!_database.MarkFaceTemplateSourceRemoved(row.Id, by, "RemovedByAdministrator", DateTime.UtcNow))
            throw new InvalidOperationException(
                "The template file was deleted, but the database is unavailable - the removal was NOT recorded.");

        var person = _database.GetPersonById(row.PersonId);
        string reason = (request.Reason ?? "").Trim();
        _database.SaveAuditEntry(new AuditEntry
        {
            Username = by,
            Action = AuditActions.CameraTemplateRemoved,
            Target = person == null ? $"PersonId {row.PersonId}" : $"PersonId {row.PersonId}: {person.Name}",
            Details = string.Create(CultureInfo.InvariantCulture,
                $"template=#{row.Id} {row.SourceKey}; source={row.SourceEventKind}#{row.SourceEventId}; camera={row.CameraName}; quality={row.QualityScore ?? 0:F1}; addedBy={row.AddedBy}; fileDeleted={(fileWasThere ? "true" : "false")}") +
                (reason.Length == 0 ? "" : "; reason=" + reason)
        });

        return Task.FromResult(true);
    }
}

public class GetPersonFaceTemplatesQueryHandler : IRequestHandler<GetPersonFaceTemplatesQuery, List<PersonFaceTemplateDto>>
{
    private readonly IFaceDatabase _database;

    public GetPersonFaceTemplatesQueryHandler(IFaceDatabase database)
    {
        _database = database;
    }

    public Task<List<PersonFaceTemplateDto>> Handle(GetPersonFaceTemplatesQuery request, CancellationToken cancellationToken)
    {
        var result = new List<PersonFaceTemplateDto>();

        // The same rule as the person's enrollment photo (fail closed).
        if (request.PersonId <= 0 ||
            (request.Scope is { IsUnscoped: false } scope &&
             !ScopeRules.AllowsPersonPhoto(scope, _database, request.PersonId)))
            return Task.FromResult(result);

        string? folder = CameraTemplateReview.FindFolder(request.EnrollPath, request.PersonId);
        if (folder == null)
            return Task.FromResult(result);

        var rows = _database.GetFaceTemplateSources(request.PersonId)
            .Where(row => !row.IsRemoved)
            .OrderByDescending(row => row.Id)
            .ToList();

        foreach (string path in CameraTemplateReview.TemplateFiles(folder))
        {
            string fileName = Path.GetFileName(path);
            string key = EnrollmentFolderIdentity.StableSourceKey(request.PersonId, fileName);
            string? sha = null;

            try { sha = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }

            // The record describes exact bytes: a file changed by hand has no record.
            var row = sha == null ? null : rows.FirstOrDefault(candidate =>
                string.Equals(candidate.SourceKey, key, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(candidate.FileSha256, sha, StringComparison.OrdinalIgnoreCase));

            result.Add(row == null
                ? new PersonFaceTemplateDto(fileName, PersonFaceTemplateDto.OriginNotRecorded,
                    null, null, "", "", null, null, null, "", null)
                : new PersonFaceTemplateDto(fileName, row.Origin, row.Id, row.CameraId, row.CameraName,
                    row.SourceEventKind, row.SourceEventId, row.QualityScore, row.FaceSizePx,
                    row.AddedBy, row.AddedUtc));
        }

        return Task.FromResult(result);
    }
}
