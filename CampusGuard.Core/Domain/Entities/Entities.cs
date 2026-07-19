namespace CampusGuard.Core.Domain.Entities;

public class AIModel
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Type { get; set; } = "Face";
    public string Version { get; set; } = "1.0.0";
    public int Dimension { get; set; } = 512;
    public double AcceptThreshold { get; set; } = 0.70;
    public double ReviewThreshold { get; set; } = 0.60;
    public bool IsActive { get; set; } = true;
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}

public class Person
{
    public int Id { get; set; }
    public string RegistrationNo { get; set; } = "";
    public string Name { get; set; } = "";
    public string PersonType { get; set; } = "Student"; // Student, Faculty, Employee, Visitor
    public int CampusId { get; set; } = 1;
    public int DepartmentId { get; set; } = 1;
    public string Status { get; set; } = "Active"; // Active, Inactive
    public DateTime ValidFrom { get; set; } = DateTime.UtcNow;
    public DateTime ValidTo { get; set; } = DateTime.UtcNow.AddYears(4);
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}

public class FaceProfile
{
    public int Id { get; set; }
    public int PersonId { get; set; }
    public double EnrollQualityScore { get; set; }
    public bool IsDefault { get; set; } = true;
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}

public class FaceEmbedding
{
    public int Id { get; set; }
    public int ProfileId { get; set; }
    public int ModelId { get; set; }
    public string SourceFile { get; set; } = "";
    public string FileSha256 { get; set; } = "";
    public float[] Embedding { get; set; } = Array.Empty<float>();
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// One reviewable unknown-face sighting (P2c). The camera worker creates
/// a record per saved unknown snapshot and stamps its Id onto the
/// AccessLog, lighting up the AccessLogs.UnknownPersonId link that was
/// always in the schema. Lifecycle: New -> Flagged/Dismissed/Enrolled
/// (see UnknownLifecycle). NOTE: one record = ONE sighting for now -
/// automatic re-identification (grouping repeat sightings of the same
/// stranger) is future work, so SeenCount stays 1 and is not claimed to
/// mean anything more.
/// </summary>
public class UnknownPerson
{
    public int Id { get; set; }
    public DateTime FirstSeenUtc { get; set; } = DateTime.UtcNow;
    public DateTime LastSeenUtc { get; set; } = DateTime.UtcNow;
    public int SeenCount { get; set; } = 1;
    public string BestSnapshotFile { get; set; } = "";
    public string CameraId { get; set; } = "";
    public string Status { get; set; } = "New";   // New | Dismissed | Flagged | Enrolled
    public string Note { get; set; } = "";
    public string? ReviewedBy { get; set; }
    public DateTime? ReviewedUtc { get; set; }
    public int? EnrolledPersonId { get; set; }
}

/// <summary>
/// One ANPR watchlist plate (P2d). PlateKey is the normalized matching
/// key (letters+digits, upper-case - see PlateWatchRules.Normalize);
/// Plate keeps the text as the admin typed it. The VisionWorker's
/// PlateWatchlistService polls this table - the old hand-edited
/// PlateWatchlist.json is imported once and then retired.
/// </summary>
public class PlateWatchEntry
{
    public int Id { get; set; }
    public string Plate { get; set; } = "";
    public string PlateKey { get; set; } = "";
    public string Category { get; set; } = "Blacklist";   // VIP | Blacklist
    public string? Notes { get; set; }
    public string CreatedBy { get; set; } = "";
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}

public class AccessLog
{
    public int Id { get; set; }
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
    public int? PersonId { get; set; }
    public int? UnknownPersonId { get; set; }
    public string CameraId { get; set; } = "";
    public double Similarity { get; set; }
    public bool IsMatch { get; set; }
    public string Direction { get; set; } = "Entry"; // Entry, Exit
    public bool LivenessVerified { get; set; }
    public double? LivenessScore { get; set; }
    public string Decision { get; set; } = "Grant"; // Grant, Review, Reject
    public string Category { get; set; } = "Normal"; // Normal, VIP, Blacklist, Unknown
    public string? ClipFile { get; set; }

    /// <summary>
    /// "Access" = formal entry/exit transaction; "Observation" = a camera
    /// saw something (EventTaxonomy.EventClassification). Legacy rows
    /// default to Observation - historically every face sighting was
    /// stored here, and a sighting is honestly an observation.
    /// </summary>
    public string EventClassification { get; set; } = "Observation";

    /// <summary>
    /// Verified | Correlated | Inferred | Unverified
    /// (EventTaxonomy.VerificationLevel).
    /// </summary>
    public string VerificationLevel { get; set; } = "Unverified";

    /// <summary>
    /// Symmetric correlation link within this table: on an ACCESS row it
    /// points to the supporting face OBSERVATION; on an observation it
    /// points back to the access transaction it verified. Null = not
    /// correlated (Observation Only / device-only transaction).
    /// </summary>
    public int? RelatedEventId { get; set; }

    /// <summary>
    /// True when this row was produced by a simulator / Admin testing
    /// tool rather than a real device. Simulated transactions are stored
    /// (clearly labelled) for demos but must NEVER actuate a physical
    /// door - see DoorAccessPolicy.
    /// </summary>
    public bool IsSimulated { get; set; }

    /// <summary>
    /// Exact evidence snapshot FILE NAME saved by the worker for THIS
    /// event (served via /snapshots/{name}). Recorded at capture time,
    /// so the dashboard never has to guess which file belongs to which
    /// event. Null = no snapshot was saved (feature off, save failed,
    /// device-only transaction) or a legacy pre-P1b row.
    /// </summary>
    public string? SnapshotFile { get; set; }
}

public class PlateEvent
{
    public int Id { get; set; }
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
    public string PlateText { get; set; } = "";
    public string CameraId { get; set; } = "";
    public double Score { get; set; }
    public string Category { get; set; } = "Normal"; // Normal, VIP, Blacklist
    public string Decision { get; set; } = "Grant"; // Grant, Reject
    public string Direction { get; set; } = "Entry"; // Entry, Exit (from the camera's configured direction)
    public string? ClipFile { get; set; }
}

public class DeviceHealth
{
    public int Id { get; set; }
    public string DeviceId { get; set; } = "";
    public string DeviceType { get; set; } = ""; // Camera, RFIDReader, DoorController
    public bool IsOnline { get; set; }
    public double? Fps { get; set; }
    public string? Resolution { get; set; }
    public DateTime LastSeenUtc { get; set; } = DateTime.UtcNow;
}

public class Watchlist
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string AlertLevel { get; set; } = "Medium";
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}

public class WatchlistEntry
{
    public int Id { get; set; }
    public int WatchlistId { get; set; }
    public int PersonId { get; set; }
    public string? Notes { get; set; }
}

/// <summary>
/// A physical access credential (RFID card, fob, QR pass) and its
/// assignment. One row per physical credential; the CredentialId is the
/// value the reader actually transmits. PersonId is intentionally NOT a
/// hard foreign key: deleting a person leaves the credential orphaned,
/// and an orphaned/unassigned credential can never grant
/// (CredentialPolicy + RecordAccessEvent both fail it).
/// </summary>
public class Credential
{
    public int Id { get; set; }
    public string CredentialId { get; set; } = ""; // what the reader transmits - unique
    public string Type { get; set; } = "RfidCard"; // RfidCard | Fob | QrCode
    public int? PersonId { get; set; }             // null = unassigned
    public string Status { get; set; } = "Active"; // Active | Revoked
    public DateTime ValidFrom { get; set; } = DateTime.UtcNow;
    public DateTime ValidTo { get; set; } = DateTime.UtcNow.AddYears(4);
    public string Notes { get; set; } = "";
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// A visitor pass issued at the reception desk (P2a - database-backed;
/// replaces the old in-memory session list). Lifecycle:
/// Expected -> Checked In -> Checked Out (see VisitorWorkflow). All
/// times UTC; the DTO layer localizes for display. Registration at the
/// desk IS the manual authorization - there is no automated approval
/// system, and none is claimed.
/// </summary>
public class Visitor
{
    public int Id { get; set; }
    public string PassId { get; set; } = "";          // VIS-yyMMdd-NNNN, unique
    public string Name { get; set; } = "";
    public string Cnic { get; set; } = "";
    public string Phone { get; set; } = "";
    public string Organization { get; set; } = "";
    public string Purpose { get; set; } = "";
    public string HostName { get; set; } = "";
    public string HostDepartment { get; set; } = "";  // optional free text
    public string Destination { get; set; } = "";
    public string Gate { get; set; } = "";
    public string Status { get; set; } = "Expected";  // Expected | Checked In | Checked Out
    public int ValidHours { get; set; } = 4;
    public DateTime? ExpectedAtUtc { get; set; }
    public DateTime? CheckInUtc { get; set; }
    public DateTime? CheckOutUtc { get; set; }
    public DateTime? ValidUntilUtc { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}

public class Alert
{
    public int Id { get; set; }
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
    public string AlertSource { get; set; } = "";
    public string Message { get; set; } = "";
    public string AlertLevel { get; set; } = "Medium";
    public bool IsAcknowledged { get; set; }
    public int? AccessLogId { get; set; }
}

public class Notification
{
    public int Id { get; set; }
    public int AlertId { get; set; }
    public string Channel { get; set; } = ""; // Email, SMS, Push, WhatsApp
    public string Recipient { get; set; } = "";
    public string Status { get; set; } = "Pending"; // Pending, Sent, Failed
    public DateTime? SentUtc { get; set; }
    public string? ErrorMessage { get; set; }
}

public class OutboxMessage
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Type { get; set; } = "";
    public string Content { get; set; } = "";
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime? ProcessedUtc { get; set; }
    public string? Error { get; set; }
}

public class CameraDevice
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Source { get; set; } = "";
    public bool Enabled { get; set; }
    public bool ShowPreview { get; set; }
    public string Direction { get; set; } = "Entry";
    public string Purpose { get; set; } = "Both";

    /// <summary>
    /// Operational role (EventTaxonomy.CameraOperationalPurpose). Decides
    /// how face events from this camera are classified. Purpose above
    /// stays the AI-pipeline selector (Face/Plate/Both); this one is the
    /// security-architecture role. Default: plain Observation.
    /// </summary>
    public string OperationalPurpose { get; set; } = "Observation";

    /// <summary>
    /// True ONLY for cameras explicitly allowed to generate formal
    /// Entry/Exit transactions (FaceAccess terminals; later AI gate
    /// crossing). Normal CCTV must stay false - a face sighting is an
    /// observation, not an entry.
    /// </summary>
    public bool IsEntryExitSource { get; set; }

    /// <summary>
    /// For AccessVerification cameras: the reader/device id this camera
    /// watches (e.g. "Rfid_Gate_1"). Correlation pairs that reader's
    /// transactions with this camera's face observations. Empty = not
    /// associated with any access point.
    /// </summary>
    public string AssociatedAccessPointId { get; set; } = "";

    /// <summary>
    /// Explicit id of the physical door controller this access device is
    /// mapped to (matched against a registered IDoorControllerAdapter).
    /// EMPTY = no controller mapped: the door will never open for this
    /// device. There is deliberately no "Door_{CameraId}" convention
    /// fallback - a real, connected, mapped controller is required.
    /// </summary>
    public string DoorControllerId { get; set; } = "";

    /// <summary>
    /// For RestrictedArea cameras: which restricted area this camera
    /// watches. Enforcement is DEFAULT-DENY: anyone not on the area's
    /// authorization list (including unknowns) raises a violation.
    /// </summary>
    public int? RestrictedAreaId { get; set; }
}

/// <summary>
/// A named restricted zone (e.g. "VC Office", "Server Room") watched by
/// one or more RestrictedArea-role cameras. Authorization is an explicit
/// member list; everyone else is denied by default.
/// </summary>
public class RestrictedArea
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public bool Enabled { get; set; } = true;
}

public class User
{
    public int Id { get; set; }
    public string Username { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Role { get; set; } = "Viewer"; // Admin | Operator | Viewer
    public bool IsActive { get; set; } = true;
    public bool MustChangePassword { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime? LastLoginUtc { get; set; }
}

/// <summary>
/// One dashboard/admin ACTION (who did what) - the human audit trail.
/// Recognition events are NOT audited here; they already live in
/// AccessLogs and PlateEvents.
/// </summary>
public class AuditEntry
{
    public int Id { get; set; }
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
    public string Username { get; set; } = "";   // who acted (or attempted login)
    public string Action { get; set; } = "";     // e.g. UserCreated, CameraDeleted, LoginFailed
    public string Target { get; set; } = "";     // what/whom it acted on
    public string Details { get; set; } = "";
}

public class AlertRule
{
    public int Id { get; set; }
    public string RuleKey { get; set; } = ""; // BlacklistFace, BlacklistPlate, CameraOffline
    public string DisplayName { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public string Recipients { get; set; } = ""; // "a@x; b@y"
    public int CooldownMinutes { get; set; } = 10;
    public int ThresholdMinutes { get; set; } // CameraOffline only
}

public class NotificationRecord
{
    public int Id { get; set; }
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
    public string RuleKey { get; set; } = "";
    public string Subject { get; set; } = "";
    public string Channel { get; set; } = "";
    public string Status { get; set; } = ""; // Pending, Sent, Failed
    public string? Error { get; set; }

    // Outbox fields (P2e). When a send fails transiently the record is
    // parked as Pending and a background retry loop re-sends it, so an
    // SMTP blip no longer loses the alert. Recipients + Body are stored
    // so the retry has everything it needs without reconstructing the
    // message. NextAttemptUtc gates the backoff; AttemptCount caps it.
    public string Recipients { get; set; } = "";
    public string Body { get; set; } = "";
    public int AttemptCount { get; set; }
    public DateTime? NextAttemptUtc { get; set; }
}
