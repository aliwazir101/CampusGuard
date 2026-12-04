using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Incidents;
using CampusGuard.Core.Application.Unknowns;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;

namespace CampusGuard.Core.Application.Users;

// ---------------------------------------------------------------------------
// SEC-1 3b (decision D13): the control-room scope rules, in ONE place. Commands
// (through AuthorizationBehavior), list queries and evidence endpoints all ask
// these functions, so a record is either visible AND actionable for an
// account, or neither. Every rule fails closed: a missing record, a missing
// camera or person link, or an unknown link type is outside a scoped account.
//
//   Unknowns, alerts, enroll-from-unknown ..... by camera (access-log alerts
//                                               use the access-event UNION
//                                               rule: camera OR person)
//   Incidents ................................. created by the account, or
//                                               any linked record in scope
//   Credentials ............................... by the owning person
//   Visitors .................................. by the host person
//   Pass scan ................................. the gate camera
//   Evidence files ............................ the record that owns the file
// ---------------------------------------------------------------------------

public static class ScopeRules
{
    /// <summary>Scope of an account as the database holds it now (fail closed).</summary>
    public static UserScope ForUsername(IFaceDatabase database, string? username)
    {
        if (string.IsNullOrWhiteSpace(username))
            return UserScope.Empty;

        return ForUser(database, database.GetUserByUsername(username.Trim()));
    }

    public static UserScope ForUser(IFaceDatabase database, User? user)
    {
        if (user == null || !user.IsActive)
            return UserScope.Empty;

        if (AccessControl.IsAdmin(user.Role))
            return UserScope.Unscoped;

        return new UserScope(
            false,
            database.GetUserCameras(user.Id),
            database.GetUserPersons(user.Id),
            user.Username);
    }

    /// <summary>True when a query was given no scope or an unscoped one.</summary>
    public static bool IsUnscoped(UserScope? scope) => scope == null || scope.IsUnscoped;

    public static bool AllowsAccessLog(UserScope scope, AccessLog? log) =>
        scope.IsUnscoped || (log != null && scope.AllowsAccessEvent(log.CameraId ?? "", log.PersonId));

    public static bool AllowsUnknown(UserScope scope, UnknownPerson? unknown) =>
        scope.IsUnscoped || (unknown != null && scope.AllowsCamera(unknown.CameraId ?? ""));

    public static bool AllowsPlateEvent(UserScope scope, PlateEvent? plate) =>
        scope.IsUnscoped || (plate != null && scope.AllowsPlateEvent(plate.CameraId ?? ""));

    public static bool AllowsVisitor(UserScope scope, Visitor? visitor) =>
        scope.IsUnscoped || (visitor != null && scope.AllowsPerson(visitor.HostPersonId));

    public static bool AllowsCredential(UserScope scope, Credential? credential) =>
        scope.IsUnscoped || (credential != null && scope.AllowsPerson(credential.PersonId));

    /// <summary>
    /// A visitor gate is a camera name or a camera's access-point id; it is in
    /// scope when a camera behind it is.
    /// </summary>
    public static bool AllowsGate(UserScope scope, IEnumerable<CameraDevice> cameras, string? gate)
    {
        if (scope.IsUnscoped)
            return true;

        string key = gate?.Trim() ?? "";
        if (key.Length == 0)
            return false;

        return cameras.Any(c =>
            (string.Equals(c.Name, key, StringComparison.OrdinalIgnoreCase) ||
             string.Equals(c.AssociatedAccessPointId, key, StringComparison.OrdinalIgnoreCase)) &&
            scope.AllowsCamera(c.Name));
    }

    /// <summary>
    /// An alert is in scope through its access event (camera OR person) or,
    /// for grouped observation alerts, through the group's camera. Alerts with
    /// neither (recognition health, enrollment screening) are campus-wide and
    /// stay with the Main Control Room.
    /// </summary>
    public static bool AllowsAlert(UserScope scope, IFaceDatabase database, Alert? alert) =>
        scope.IsUnscoped ||
        (alert != null && AllowsAlert(scope, database, alert.AccessLogId, database.GetObservationAlertGroup(alert.Id)));

    public static bool AllowsAlert(UserScope scope, IFaceDatabase database, int? accessLogId, ObservationAlertGroup? group)
    {
        if (scope.IsUnscoped)
            return true;

        if (accessLogId is int logId && AllowsAccessLog(scope, database.GetAccessLogById(logId)))
            return true;

        return group != null && scope.AllowsCamera(group.CameraId ?? "");
    }

    /// <summary>Incidents the account created, or with any linked record in scope.</summary>
    public static bool AllowsIncident(UserScope scope, IFaceDatabase database, Incident? incident)
    {
        if (scope.IsUnscoped)
            return true;

        if (incident == null)
            return false;

        if (scope.Username != null &&
            string.Equals(incident.CreatedBy?.Trim(), scope.Username, StringComparison.OrdinalIgnoreCase))
            return true;

        foreach (var link in database.GetIncidentLinks(incident.Id))
        {
            if (AllowsIncidentLink(scope, database, link.LinkType, link.ReferenceId, link.DisplayLabel))
                return true;
        }

        return false;
    }

    /// <summary>
    /// One incident link. Vehicle plates and unknown link types never place an
    /// incident in a control room (the plate watchlist is campus-wide).
    /// </summary>
    public static bool AllowsIncidentLink(
        UserScope scope, IFaceDatabase database, string? linkType, int referenceId, string? cameraLabel = null)
    {
        if (scope.IsUnscoped)
            return true;

        switch (linkType)
        {
            case IncidentLinkTypes.Camera:
                var camera = database.GetCameras().FirstOrDefault(c => c.Id == referenceId);
                return scope.AllowsCamera(camera?.Name ?? cameraLabel ?? "");
            case IncidentLinkTypes.Person:
                return scope.AllowsPerson(referenceId);
            case IncidentLinkTypes.AccessLog:
                return AllowsAccessLog(scope, database.GetAccessLogById(referenceId));
            case IncidentLinkTypes.Alert:
                return AllowsAlert(scope, database, database.GetAlertById(referenceId));
            case IncidentLinkTypes.PlateEvent:
                return AllowsPlateEvent(scope, database.GetPlateEventById(referenceId));
            case IncidentLinkTypes.UnknownPerson:
                return AllowsUnknown(scope, database.GetUnknownPersonById(referenceId));
            case IncidentLinkTypes.Visitor:
                return AllowsVisitor(scope, database.GetVisitorById(referenceId));
            default:
                return false;
        }
    }

    /// <summary>
    /// The records that own an evidence file (face snapshot, unknown crop or
    /// full frame, plate crop, clip). <c>unknown_full_*</c> frames belong to
    /// the unknown whose crop has the same suffix.
    /// </summary>
    public static IReadOnlyList<EvidenceOwner> FindEvidenceOwners(IFaceDatabase database, string? fileName)
    {
        string name = Path.GetFileName(fileName ?? "");
        if (string.IsNullOrWhiteSpace(name))
            return Array.Empty<EvidenceOwner>();

        return database.FindEvidenceOwners(UnknownEvidenceFiles.GetFaceCropFileName(name) ?? name);
    }

    public static bool AllowsEvidenceOwner(UserScope scope, EvidenceOwner owner) =>
        scope.IsUnscoped ||
        (owner.Kind == EvidenceOwnerKinds.AccessLog
            ? scope.AllowsAccessEvent(owner.CameraId ?? "", owner.PersonId)
            : scope.AllowsCamera(owner.CameraId ?? ""));

    /// <summary>An evidence file is in scope when ANY record that owns it is.</summary>
    public static bool AllowsEvidenceFile(UserScope scope, IFaceDatabase database, string? fileName) =>
        scope.IsUnscoped ||
        FindEvidenceOwners(database, fileName).Any(owner => AllowsEvidenceOwner(scope, owner));

    /// <summary>
    /// A person's enrollment photo: an assigned person, or one seen on an
    /// assigned camera (the scoped event lists show those people's cards).
    /// </summary>
    public static bool AllowsPersonPhoto(UserScope scope, IFaceDatabase database, int personId) =>
        scope.IsUnscoped ||
        scope.AllowsPerson(personId) ||
        (personId > 0 && scope.CameraNames.Count > 0 &&
         database.PersonSeenOnCameras(personId, scope.CameraNames.ToArray()));
}

/// <summary>
/// What a scoped command may touch, for <see cref="IScopedRequest"/>. Each
/// method answers "is this target inside the acting account's scope".
/// </summary>
public sealed class RequestScope
{
    public RequestScope(IFaceDatabase database, UserScope scope)
    {
        Database = database;
        Scope = scope;
    }

    public IFaceDatabase Database { get; }

    public UserScope Scope { get; }

    public bool Camera(string? cameraName) =>
        Scope.IsUnscoped || (!string.IsNullOrWhiteSpace(cameraName) && Scope.AllowsCamera(cameraName.Trim()));

    public bool CameraById(int cameraId) =>
        Scope.IsUnscoped ||
        Camera(Database.GetCameras().FirstOrDefault(c => c.Id == cameraId)?.Name);

    public bool Person(int? personId) => Scope.AllowsPerson(personId);

    public bool Gate(string? gate) => ScopeRules.AllowsGate(Scope, Database.GetCameras(), gate);

    public bool AccessLog(int accessLogId) =>
        ScopeRules.AllowsAccessLog(Scope, Database.GetAccessLogById(accessLogId));

    public bool Alert(int alertId) =>
        ScopeRules.AllowsAlert(Scope, Database, Database.GetAlertById(alertId));

    public bool Unknown(int unknownId) =>
        ScopeRules.AllowsUnknown(Scope, Database.GetUnknownPersonById(unknownId));

    public bool Incident(int incidentId) =>
        ScopeRules.AllowsIncident(Scope, Database, Database.GetIncidentById(incidentId));

    public bool IncidentLink(string? linkType, int referenceId) =>
        ScopeRules.AllowsIncidentLink(Scope, Database, linkType, referenceId);

    public bool Visitor(int visitorId) =>
        ScopeRules.AllowsVisitor(Scope, Database.GetVisitorById(visitorId));

    public bool Credential(int credentialId) =>
        ScopeRules.AllowsCredential(Scope, Database.GetCredentials().FirstOrDefault(c => c.Id == credentialId));

    public bool EvidenceFile(string? fileName) =>
        ScopeRules.AllowsEvidenceFile(Scope, Database, fileName);

    /// <summary>
    /// A person named next to an access event or alert in the same request
    /// is in scope when that event is (the UNION rule shows its person).
    /// </summary>
    public bool PersonOfEvent(int personId, int? accessLogId, int? alertId)
    {
        if (Person(personId))
            return true;

        if (accessLogId is int logId)
        {
            var log = Database.GetAccessLogById(logId);
            if (log?.PersonId == personId && ScopeRules.AllowsAccessLog(Scope, log))
                return true;
        }

        if (alertId is int id && Database.GetAlertById(id)?.AccessLogId is int alertLogId)
        {
            var log = Database.GetAccessLogById(alertLogId);
            if (log?.PersonId == personId && ScopeRules.AllowsAccessLog(Scope, log))
                return true;
        }

        return false;
    }
}
