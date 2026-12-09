using CampusGuard.Core.Application.AccessLogs.Queries;
using CampusGuard.Core.Application.CameraMatches;
using CampusGuard.Core.Application.Evidence;
using CampusGuard.Core.Application.Vehicles.Queries;
using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;

namespace CampusGuard.Core.Application.Activity;

/// <summary>
/// UI-2: the one mapper from an access log or a plate event to an
/// <see cref="ActivityRecordDto"/>. Pure and static. The query maps database
/// rows and the page maps the Worker's live payloads; every overload ends in
/// the same private function for its stream, so a pushed record and the same
/// row loaded later are equal.
/// <para>
/// That is why the mapper does not trust the texts a payload carries for an
/// unknown face: the Worker sends "Unknown" with an empty registration no,
/// the older queries build "Unknown #12", "Visitor" and "-". Here an unknown
/// is always "Unknown person" with no registration no and no person type.
/// </para>
/// </summary>
public static class ActivityRecordMapper
{
    public const string UnknownPersonName = "Unknown person";
    public const string UnreadPlate = "Unread plate";

    /// <summary>The crop status the retention sweep leaves behind.</summary>
    private const string CropExpired = "Expired";

    // ---- access logs ---------------------------------------------------

    /// <summary>A live payload, or a row an older query already projected.</summary>
    public static ActivityRecordDto From(AccessLogDto log, IEnumerable<CameraDevice> cameras) => Face(
        log.Id, log.TimestampLocal, log.PersonId, log.PersonName, log.PersonType, log.RegistrationNo,
        log.CameraId, log.Similarity, log.IsMatch, log.Direction, log.LivenessVerified, log.LivenessScore,
        log.Decision, log.Category, log.EventClassification, log.VerificationLevel, log.RelatedEventId,
        log.SnapshotFile, log.EvidenceExpiredUtc.HasValue, log.IsSimulated, log.AccessAuthorityRevoked, cameras);

    /// <summary>
    /// A database row. <paramref name="person"/> is the row's person when it
    /// has one; <paramref name="authorityRevoked"/> comes from
    /// <see cref="AccessAuthorityProjection"/>.
    /// </summary>
    public static ActivityRecordDto From(
        AccessLog log, Person? person, bool authorityRevoked, IEnumerable<CameraDevice> cameras) => Face(
        log.Id, log.TimestampUtc.ToLocalTime(), log.PersonId, person?.Name, person?.PersonType, person?.RegistrationNo,
        log.CameraId, log.Similarity, log.IsMatch, log.Direction, log.LivenessVerified, log.LivenessScore,
        log.Decision, log.Category, log.EventClassification, log.VerificationLevel, log.RelatedEventId,
        log.SnapshotFile, log.EvidenceExpiredUtc.HasValue, log.IsSimulated, authorityRevoked, cameras);

    // ---- plate events --------------------------------------------------

    public static ActivityRecordDto From(PlateEventDto plate, IEnumerable<CameraDevice> cameras) => Plate(
        plate.Id, plate.TimestampLocal, plate.PlateText, plate.CameraId, plate.Category, plate.Decision,
        plate.Direction, plate.CropFile, plate.CropStatus, cameras);

    public static ActivityRecordDto From(PlateEvent plate, IEnumerable<CameraDevice> cameras) => Plate(
        plate.Id, plate.TimestampUtc.ToLocalTime(), plate.PlateText, plate.CameraId, plate.Category, plate.Decision,
        plate.Direction, plate.CropFile, plate.CropStatus, cameras);

    // ---- the two rules -------------------------------------------------

    /// <summary>
    /// The panel rule: an access log classified Access is an Access record;
    /// every other access log (and every plate event) is an observation.
    /// </summary>
    public static ActivityPanelKind PanelOf(string? eventClassification) =>
        string.Equals(eventClassification, EventClassification.Access, StringComparison.OrdinalIgnoreCase)
            ? ActivityPanelKind.Access
            : ActivityPanelKind.Observations;

    private static ActivityRecordDto Face(
        int id, DateTime timestampLocal, int? personId, string? personName, string? personType,
        string? registrationNo, string? cameraId, double similarity, bool isMatch, string? direction,
        bool livenessVerified, double? livenessScore, string? decision, string? category,
        string? eventClassification, string? verificationLevel, int? relatedEventId, string? snapshotFile,
        bool evidenceExpired, bool isSimulated, bool authorityRevoked, IEnumerable<CameraDevice> cameras)
    {
        var panel = PanelOf(eventClassification);
        bool watchlist = string.Equals(category, PersonCategory.Blacklist, StringComparison.OrdinalIgnoreCase);

        // Only a camera observation can lose its authority later; an access
        // transaction keeps its own stored decision.
        bool revoked = authorityRevoked && panel == ActivityPanelKind.Observations;

        var outcome = panel == ActivityPanelKind.Access
            ? ActivityOutcomes.FromAccess(decision, direction)
            : ActivityOutcomes.FromCameraMatch(CameraMatchOutcome.Classify(
                revoked, watchlist, category, isMatch, decision, livenessScore, livenessVerified, verificationLevel));

        ActivitySubjectKind subject;
        string name;
        string type = "";
        string regNo = "";

        if (IdentityReview.IsCoverageReview(category))
        {
            subject = ActivitySubjectKind.IdentityUnverified;
            name = IdentityReview.Label;
            personId = null;
        }
        else if (personId.HasValue)
        {
            subject = ActivitySubjectKind.Person;
            name = Text(personName);
            if (name.Length == 0) name = $"Person #{personId.Value}";
            type = Text(personType);
            regNo = Text(registrationNo);
        }
        else
        {
            subject = ActivitySubjectKind.Unknown;
            name = UnknownPersonName;
        }

        string? evidence = !evidenceExpired && FaceSnapshotFiles.IsSupported(snapshotFile) ? snapshotFile : null;

        return new ActivityRecordDto(
            Key: $"F{id}",
            RowId: id,
            TimestampLocal: timestampLocal,
            Panel: panel,
            DeviceKind: ActivityDevices.Kind(cameraId, cameras),
            DeviceName: ActivityDevices.DisplayName(cameraId),
            SourceDeviceId: cameraId ?? "",
            SubjectKind: subject,
            DisplayName: name,
            PersonId: personId,
            RegistrationNo: regNo,
            PersonType: type,
            Direction: Text(direction),
            Decision: Text(decision),
            Category: Text(category),
            Outcome: outcome,
            EvidenceFile: evidence,
            RelatedEventId: relatedEventId,
            IsSimulated: isSimulated,
            AuthorityRevoked: revoked,
            IsWatchlist: watchlist,
            MatchScore: similarity);
    }

    private static ActivityRecordDto Plate(
        int id, DateTime timestampLocal, string? plateText, string? cameraId, string? category,
        string? decision, string? direction, string? cropFile, string? cropStatus, IEnumerable<CameraDevice> cameras)
    {
        // A plate event is always a plate reader's record, whatever else the
        // camera that read it does; the registry is not consulted.
        _ = cameras;

        string text = Text(plateText);
        bool expired = string.Equals(cropStatus, CropExpired, StringComparison.OrdinalIgnoreCase);
        var outcome = ActivityOutcomes.FromPlate(category);

        return new ActivityRecordDto(
            Key: $"V{id}",
            RowId: id,
            TimestampLocal: timestampLocal,
            Panel: ActivityPanelKind.Observations,
            DeviceKind: ActivityDeviceKind.Anpr,
            DeviceName: ActivityDevices.DisplayName(cameraId),
            SourceDeviceId: cameraId ?? "",
            SubjectKind: ActivitySubjectKind.Vehicle,
            DisplayName: text.Length == 0 ? UnreadPlate : text,
            PersonId: null,
            RegistrationNo: "",
            PersonType: "",
            Direction: Text(direction),
            Decision: Text(decision),
            Category: Text(category),
            Outcome: outcome,
            EvidenceFile: !expired && PlateCropFiles.IsSupported(cropFile) ? cropFile : null,
            RelatedEventId: null,
            IsSimulated: false,
            AuthorityRevoked: false,
            IsWatchlist: outcome == ActivityOutcome.WatchlistPlate,
            MatchScore: null);
    }

    /// <summary>Trimmed text; the "-" the older queries use for "none" is none here.</summary>
    private static string Text(string? value)
    {
        string text = value?.Trim() ?? "";
        return text == "-" ? "" : text;
    }
}
