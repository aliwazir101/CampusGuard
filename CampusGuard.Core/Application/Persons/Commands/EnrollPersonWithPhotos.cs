using System.Security.Cryptography;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Configuration;
using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;

namespace CampusGuard.Core.Application.Persons.Commands;

public record UploadedPhoto(string FileName, byte[] Content);

/// <summary>R2: one uploaded photo matching an existing DIFFERENT person.</summary>
public record EnrollmentScreeningConflict(
    int PhotoIndex,
    string PhotoFileName,
    int MatchedPersonId,
    string MatchedPersonName,
    string MatchedCategory,
    double Similarity);

/// <summary>
/// U13.5: nearest active-gallery identity for diagnostic review. A candidate
/// can be below the strict enrollment-conflict threshold and must never be
/// treated as a confirmed identity decision.
/// </summary>
public record EnrollmentScreeningCandidate(
    int PhotoIndex,
    string PhotoFileName,
    int MatchedPersonId,
    string MatchedPersonName,
    string MatchedCategory,
    double Similarity);

/// <summary>
/// U13.5.1: the exact aligned face image used to generate the comparison
/// embedding. Operator-facing tools display this instead of pretending the
/// original full image is the processed face crop.
/// </summary>
public record EnrollmentScreeningPreview(
    int PhotoIndex,
    string PhotoFileName,
    byte[] AlignedFaceContent);

/// <summary>
/// U13.5.1: diagnostic dimensions for the generated embedding and cached
/// gallery. This distinguishes a genuinely weak image from a gallery/model
/// vector incompatibility.
/// </summary>
public record EnrollmentScreeningDiagnostic(
    int PhotoIndex,
    int CandidateEmbeddingLength,
    int GalleryTemplateCount,
    int ComparableTemplateCount);

/// <summary>
/// R2: screening outcome. Available=false means the check could NOT run in
/// this process (missing AI models) - recorded honestly, never silently
/// treated as "no conflict". The VisionWorker gallery re-screens new files
/// fail-closed at load time as the backstop.
/// </summary>
public record EnrollmentScreeningProblem(
    int PhotoIndex,
    string PhotoFileName,
    string Code,
    string Message)
{
    /// <summary>No face was found in the photo or in any recovered copy.</summary>
    public const string NoClearFaceCode = "NoFaceAfterOrientationSearch";

    /// <summary>REC-2: what the operator reads; it says what to do.</summary>
    public const string NoClearFaceMessage =
        "No clear face found. Use a front-facing photo taken from about " +
        "1 to 1.5 m, with the whole head in the picture.";
}

/// <summary>
/// REC-2: the exact image face detection succeeded on for one accepted photo.
/// Recovered=false: the uploaded bytes themselves (the original was read).
/// Recovered=true: the copy recovery found the face in (rotated and/or
/// rescaled, encoded as <see cref="RecoveredExtension"/>). The enrolment
/// command saves these bytes, so the Worker's gallery, which detects on the
/// saved file as it is, finds the same face the dashboard found.
/// </summary>
public record EnrollmentScreeningDetectedPhoto(
    int PhotoIndex,
    byte[] Content,
    bool Recovered)
{
    public const string RecoveredExtension = ".jpg";
}

public record EnrollmentScreeningResult(
    bool Available,
    IReadOnlyList<EnrollmentScreeningConflict> Conflicts,
    string? UnavailableReason = null,
    IReadOnlyList<EnrollmentScreeningProblem>? Problems = null,
    IReadOnlyList<EnrollmentScreeningCandidate>? Candidates = null,
    double ScreeningThreshold = 0d,
    IReadOnlyList<EnrollmentScreeningPreview>? Previews = null,
    IReadOnlyList<EnrollmentScreeningDiagnostic>? Diagnostics = null,
    IReadOnlyList<EnrollmentScreeningDetectedPhoto>? DetectedPhotos = null);

/// <summary>R2: implemented in Infrastructure (needs the face models).</summary>
public interface IEnrollmentScreeningService
{
    EnrollmentScreeningResult Screen(IReadOnlyList<UploadedPhoto> photos, int? excludePersonId);
}

/// <summary>
/// Dashboard photo-upload enrollment. RegistrationNo resolves the database
/// person; PersonId resolves the on-disk folder. Display names are never used
/// as identity keys, so duplicate names and later renames stay safe.
/// </summary>
[RequiresRole(AccessControl.Operator)]
public record EnrollPersonWithPhotosCommand(
    string Name,
    string RegistrationNo,
    string PersonType,
    string Category,
    IReadOnlyList<UploadedPhoto> Photos,
    string DestinationEnrollPath,
    string? CreatedByUsername = null,
    // R2: administrator-only escape hatch when face screening reports a
    // conflict (for example genuine identical twins). Ignored for
    // non-admin users; every use is audited.
    bool OverrideScreeningConflict = false
) : IRequest<bool>, IAuthorizedRequest;

public class EnrollPersonWithPhotosCommandHandler : IRequestHandler<EnrollPersonWithPhotosCommand, bool>
{
    private const int MaxPhotoBytes = 10 * 1024 * 1024;
    private static readonly string[] AllowedExtensions = { ".jpg", ".jpeg", ".png", ".bmp" };
    private readonly IFaceDatabase _database;
    private readonly IEnrollmentScreeningService _screening;
    private readonly RecognitionOptions _options;

    public EnrollPersonWithPhotosCommandHandler(
        IFaceDatabase database,
        IEnrollmentScreeningService screening,
        RecognitionOptions options)
    {
        _database = database;
        _screening = screening;
        _options = options;
    }

    public Task<bool> Handle(
        EnrollPersonWithPhotosCommand request,
        CancellationToken cancellationToken)
    {
        string name = request.Name?.Trim() ?? string.Empty;
        string regNo = request.RegistrationNo?.Trim() ?? string.Empty;
        string category = string.IsNullOrWhiteSpace(request.Category)
            ? "Normal"
            : request.Category.Trim();
        string personType = string.IsNullOrWhiteSpace(request.PersonType)
            ? "Student"
            : request.PersonType.Trim();

        Validate(name, regNo, request.Photos);

        var persons = _database.GetPersons().ToList();
        var existing = persons.FirstOrDefault(p =>
            p.RegistrationNo.Equals(regNo, StringComparison.OrdinalIgnoreCase));

        User? creator = string.IsNullOrEmpty(request.CreatedByUsername)
            ? null
            : _database.GetUserByUsername(request.CreatedByUsername);
        bool creatorIsAdmin = AccessControl.IsAdmin(creator?.Role);

        // SEC-1 D14: Blacklist and VIP drive campus-wide alerts, so only an
        // administrator (by the database role) may enroll into them.
        if (!creatorIsAdmin &&
            (category.Equals(PersonCategory.Blacklist, StringComparison.OrdinalIgnoreCase) ||
             category.Equals(PersonCategory.Vip, StringComparison.OrdinalIgnoreCase)))
        {
            throw new AccessDeniedException(
                nameof(EnrollPersonWithPhotosCommand),
                $"{category} enrollment requires Admin");
        }

        bool adminOverrideApproved = false;

        // REC-2: the images screening found each face in, by photo index.
        // Empty when screening did not run; the uploads are then saved as is.
        var detectedPhotos = new Dictionary<int, EnrollmentScreeningDetectedPhoto>();

        // R2.1: screening happens BEFORE any person row or photo is written.
        // Block mode now fails closed when the Web process cannot screen, and
        // invalid enrollment photos (no face, multiple faces, failed align or
        // failed embedding) are rejected rather than silently deferred.
        if (_options.EnrollmentScreeningThreshold > 0)
        {
            string screenTarget = $"'{name}' (registration {regNo})";
            var screening = _screening.Screen(request.Photos, existing?.Id);
            var problems = screening.Problems ??
                Array.Empty<EnrollmentScreeningProblem>();

            if (screening.Available)
            {
                foreach (var detected in screening.DetectedPhotos ??
                             Array.Empty<EnrollmentScreeningDetectedPhoto>())
                {
                    if (detected.Content is { Length: > 0 })
                        detectedPhotos[detected.PhotoIndex] = detected;
                }
            }

            if (!screening.Available)
            {
                string reason = screening.UnavailableReason ??
                    "Screening unavailable in the dashboard process.";

                if (_options.EnrollmentScreeningFailClosedWhenUnavailable)
                {
                    RecordScreeningEvent(
                        request.CreatedByUsername,
                        "EnrollmentScreeningUnavailableBlocked",
                        screenTarget,
                        reason,
                        "Warning",
                        $"Enrollment for {screenTarget} was blocked because face " +
                        $"screening could not run: {reason}");

                    throw new InvalidOperationException(
                        "Face screening is temporarily unavailable. Enrollment " +
                        "was not saved. Verify the face models and restart the Web " +
                        "application before trying again.");
                }

                RecordScreeningEvent(
                    request.CreatedByUsername,
                    "EnrollmentScreeningSkipped",
                    screenTarget,
                    reason,
                    "Warning",
                    $"Enrollment for {screenTarget} was NOT face-screened: {reason} " +
                    "The VisionWorker gallery will re-screen the new photos at load time.");
            }
            else if (problems.Count > 0)
            {
                var first = problems
                    .OrderBy(problem => problem.PhotoIndex)
                    .First();

                string extra = problems.Count > 1
                    ? $" (+{problems.Count - 1} more photo issue(s))"
                    : "";

                string summary =
                    $"photo '{first.PhotoFileName}' failed enrollment validation: " +
                    $"{first.Message}{extra}";

                RecordScreeningEvent(
                    request.CreatedByUsername,
                    "EnrollmentPhotoValidationBlocked",
                    screenTarget,
                    summary,
                    "Warning",
                    $"Enrollment for {screenTarget} was blocked: {summary}");

                // REC-2: the no-face message already says what to do.
                string advice = first.Code == EnrollmentScreeningProblem.NoClearFaceCode
                    ? ""
                    : ". Use a clear image containing exactly one usable face.";

                throw new ArgumentException(
                    "Enrollment photo validation: " + summary + advice);
            }
            else if (screening.Conflicts.Count > 0)
            {
                var top = screening.Conflicts.OrderByDescending(c => c.Similarity).First();
                bool blacklistHit = screening.Conflicts.Any(
                    c => c.MatchedCategory == PersonCategory.Blacklist);
                string extra = screening.Conflicts.Count > 1
                    ? $" (+{screening.Conflicts.Count - 1} more photo(s) in conflict)"
                    : "";
                string summary =
                    $"uploaded photo '{top.PhotoFileName}' matches existing person " +
                    $"'{top.MatchedPersonName}' (PersonId {top.MatchedPersonId}, " +
                    $"{top.MatchedCategory}) at {top.Similarity:F2}{extra}";
                string alertLevel = blacklistHit ? "Critical" : "Warning";
                bool warnMode = string.Equals(
                    _options.EnrollmentScreeningMode, "Warn", StringComparison.OrdinalIgnoreCase);

                if (warnMode)
                {
                    RecordScreeningEvent(
                        request.CreatedByUsername, "EnrollmentScreeningWarned",
                        screenTarget, summary, alertLevel,
                        $"Enrollment for {screenTarget} proceeded in Warn mode despite a face conflict: {summary}.");
                }
                else if (request.OverrideScreeningConflict)
                {
                    if (!creatorIsAdmin)
                    {
                        RecordScreeningEvent(
                            request.CreatedByUsername, "EnrollmentScreeningBlocked",
                            screenTarget, summary + " (non-admin override attempt)", alertLevel,
                            $"Enrollment for {screenTarget} blocked by face screening: {summary}. A non-admin attempted the override.");

                        throw new ArgumentException(
                            $"Face screening: {summary}. Only an administrator can override this conflict.");
                    }

                    RecordScreeningEvent(
                        request.CreatedByUsername, "EnrollmentScreeningOverridden",
                        screenTarget, summary, alertLevel,
                        $"ADMIN OVERRIDE: enrollment for {screenTarget} proceeded despite a face conflict: {summary}.");

                    adminOverrideApproved = true;
                }
                else
                {
                    RecordScreeningEvent(
                        request.CreatedByUsername, "EnrollmentScreeningBlocked",
                        screenTarget, summary, alertLevel,
                        $"Enrollment for {screenTarget} blocked by face screening: {summary}.");

                    throw new ArgumentException(
                        (blacklistHit ? "SECURITY - face screening: " : "Face screening: ") +
                        summary + ". Enrollment blocked - fix the photos, or an " +
                        "administrator can use the override option after verifying " +
                        "this is genuinely a different person.");
                }
            }
        }

        int personId;
        string authoritativeName;
        bool created;

        if (existing != null)
        {
            if (!existing.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException(
                    $"Registration number '{regNo}' belongs to '{existing.Name}', " +
                    $"not '{name}'. Open that person record to add photos.",
                    nameof(request.RegistrationNo));
            }

            // SEC-1: fail closed. Anyone but an Admin (by the database role,
            // including an unknown or demoted creator) needs the person in scope.
            if (!creatorIsAdmin &&
                (creator == null || !_database.GetUserPersons(creator.Id).Contains(existing.Id)))
            {
                throw new ArgumentException(
                    "This person is outside your control room's scope - " +
                    "an administrator can add the photos or assign the person to you.");
            }

            personId = existing.Id;
            authoritativeName = existing.Name;
            created = false;
        }
        else
        {
            personId = _database.SavePerson(new Person
            {
                Name = name,
                RegistrationNo = regNo,
                PersonType = personType,
                Status = "Active",
                ValidFrom = DateTime.UtcNow,
                ValidTo = DateTime.UtcNow.AddYears(4)
            });

            if (personId <= 0)
                throw new InvalidOperationException("The person record could not be created.");

            authoritativeName = name;
            created = true;

            if (creator != null && !creatorIsAdmin)
                _database.AddUserPerson(creator.Id, personId);
        }

        string targetDir = EnrollmentFolderIdentity.ResolveDirectoryForWrite(
            request.DestinationEnrollPath,
            personId,
            authoritativeName,
            category);

        int index = Directory.GetFiles(targetDir).Length;
        var writtenOverrideFiles = new List<(string SourceKey, string Sha256)>();

        for (int photoIndex = 0; photoIndex < request.Photos.Count; photoIndex++)
        {
            var photo = request.Photos[photoIndex];

            // REC-2: save the image screening found the face in. When recovery
            // was needed (rotated, enlarged or reduced), the uploaded bytes
            // have no face the Worker can find, so saving them would leave the
            // person without a template. Every check below (name, hash,
            // override record) describes exactly the bytes written.
            bool recovered = detectedPhotos.TryGetValue(photoIndex, out var detected) &&
                detected.Recovered;
            byte[] content = recovered ? detected!.Content : photo.Content;
            string ext = recovered
                ? EnrollmentScreeningDetectedPhoto.RecoveredExtension
                : Path.GetExtension(photo.FileName ?? ".jpg").ToLowerInvariant();
            string fileName = $"person_{personId}_{index}{ext}";
            string file = Path.Combine(targetDir, fileName);

            // REC-1 R2: the folder's file count can go DOWN now (a camera
            // template was removed), so a numbered name may already be taken.
            // Never overwrite an existing template.
            while (File.Exists(file))
            {
                index++;
                fileName = $"person_{personId}_{index}{ext}";
                file = Path.Combine(targetDir, fileName);
            }

            File.WriteAllBytes(file, content);

            string sourceKey = EnrollmentFolderIdentity.StableSourceKey(personId, fileName);
            string sha256 = Convert.ToHexString(SHA256.HashData(content));

            if (adminOverrideApproved)
                writtenOverrideFiles.Add((sourceKey, sha256));

            // REC-1 R2: record where this template came from (who, when). The
            // record is metadata; it never decides whether the photo is saved.
            try
            {
                _database.SaveFaceTemplateSource(new FaceTemplateSource
                {
                    PersonId = personId,
                    SourceKey = sourceKey,
                    FileSha256 = sha256,
                    Origin = FaceTemplateOrigins.Photo,
                    AddedBy = request.CreatedByUsername ?? "system",
                    AddedUtc = DateTime.UtcNow
                });
            }
            catch
            {
                // Listed as "origin not recorded"; the photo itself is in place.
            }

            index++;
        }

        foreach (var overrideFile in writtenOverrideFiles)
        {
            _database.SaveAuditEntry(new AuditEntry
            {
                Username = request.CreatedByUsername ?? "system",
                Action = "EnrollmentScreeningOverrideFile",
                Target = $"PersonId {personId}",
                Details =
                    $"sourceKey={overrideFile.SourceKey};" +
                    $"sha256={overrideFile.Sha256};" +
                    $"approvedBy={request.CreatedByUsername ?? "system"}"
            });
        }

        _database.SaveAuditEntry(new AuditEntry
        {
            Username = request.CreatedByUsername ?? "system",
            Action = created ? "PersonEnrolled" : "PhotosAdded",
            Target = $"PersonId {personId}: {authoritativeName}",
            Details = $"registration={regNo}, category={category}, " +
                $"{request.Photos.Count} photo(s) uploaded"
        });

        return Task.FromResult(true);
    }

    /// <summary>Best-effort audit + operational alert; never allowed to
    /// break the enrollment path itself.</summary>
    private void RecordScreeningEvent(
        string? username,
        string action,
        string target,
        string details,
        string alertLevel,
        string alertMessage)
    {
        try
        {
            _database.SaveAuditEntry(new AuditEntry
            {
                Username = username ?? "system",
                Action = action,
                Target = target,
                Details = details
            });
        }
        catch
        {
            // Audit is best-effort here.
        }

        try
        {
            _database.SaveAlert(new Alert
            {
                TimestampUtc = DateTime.UtcNow,
                AlertSource = "EnrollmentScreening",
                Message = alertMessage,
                AlertLevel = alertLevel,
                IsAcknowledged = false
            });
        }
        catch
        {
            // Alerts are best-effort here.
        }
    }

    private static void Validate(
        string name,
        string regNo,
        IReadOnlyList<UploadedPhoto>? photos)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Name is required.", nameof(name));

        if (string.IsNullOrWhiteSpace(regNo))
            throw new ArgumentException("Registration number is required.", nameof(regNo));

        if (photos == null || photos.Count == 0)
            throw new ArgumentException("At least one photo is required.", nameof(photos));

        foreach (var photo in photos)
        {
            string ext = Path.GetExtension(photo.FileName ?? string.Empty).ToLowerInvariant();

            if (!AllowedExtensions.Contains(ext))
                throw new ArgumentException(
                    $"'{photo.FileName}' is not a supported image (jpg/jpeg/png/bmp).");

            if (photo.Content == null || photo.Content.Length == 0)
                throw new ArgumentException($"'{photo.FileName}' is empty.");

            if (photo.Content.Length > MaxPhotoBytes)
                throw new ArgumentException($"'{photo.FileName}' is larger than 10 MB.");
        }
    }
}
