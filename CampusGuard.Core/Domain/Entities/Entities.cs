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

    /// <summary>SEC-1 retention: when the sweep deleted BestSnapshotFile (then cleared).</summary>
    public DateTime? EvidenceExpiredUtc { get; set; }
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

/// <summary>
/// A university-managed vehicle identity. This is intentionally separate
/// from the VIP/blacklist watchlist: the registry describes ownership,
/// validity and administrative status, while the watchlist remains the
/// explicit high-attention ANPR policy source.
/// </summary>
public class RegisteredVehicle
{
    public int Id { get; set; }
    public string Plate { get; set; } = "";
    public string PlateKey { get; set; } = "";
    public string OwnershipType { get; set; } = "University";
    public int? OwnerPersonId { get; set; }
    public string Department { get; set; } = "";
    public string VehicleType { get; set; } = "Car";
    public string MakeModel { get; set; } = "";
    public string Color { get; set; } = "";
    public string RegistrationNumber { get; set; } = "";
    public DateTime ValidFromUtc { get; set; } = DateTime.UtcNow.Date;
    public DateTime ValidUntilUtc { get; set; } = DateTime.UtcNow.AddYears(1).Date;
    public string Status { get; set; } = "Active";
    public string SecurityCategory { get; set; } = "Normal";
    public string AllowedGates { get; set; } = "";
    public string Notes { get; set; } = "";
    public string CreatedBy { get; set; } = "";
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public string UpdatedBy { get; set; } = "";
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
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

    /// <summary>
    /// SEC-1 retention: when the sweep deleted this row's snapshot or clip and
    /// cleared the pointer. A null SnapshotFile with this set is EXPIRED, not
    /// a legacy row: never guess a neighbouring file for it.
    /// </summary>
    public DateTime? EvidenceExpiredUtc { get; set; }
}


/// <summary>
/// Durable state for one formal access transaction. The access row remains
/// the official Entry/Exit record; this companion row owns correlation,
/// replay protection and exactly-once door-command claiming.
/// </summary>
public class AccessCorrelation
{
    public int AccessLogId { get; set; }
    public string ReplayKey { get; set; } = "";
    public string CredentialReference { get; set; } = "";
    public int? CredentialPersonId { get; set; }
    /// <summary>
    /// Stable visitor identity for visitor-pass access transactions. Null for
    /// staff/student credentials. Visitor access never fabricates a PersonId.
    /// </summary>
    public int? VisitorId { get; set; }
    public string AccessPointId { get; set; } = "";
    public bool FaceVerificationRequired { get; set; }
    public string State { get; set; } = "NotRequired";
    public DateTime StartedUtc { get; set; } = DateTime.UtcNow;
    public DateTime? ExpiresUtc { get; set; }
    public DateTime? CompletedUtc { get; set; }
    public int? FaceObservationId { get; set; }
    public int? FacePersonId { get; set; }
    public string FaceCameraId { get; set; } = "";
    public string Reason { get; set; } = "";
    public int Version { get; set; } = 1;
    public string DoorControllerId { get; set; } = "";
    public string DoorCommandState { get; set; } = "NotRequested";
    public string DoorCommandToken { get; set; } = "";
    public DateTime? DoorCommandClaimedUtc { get; set; }
    public DateTime? DoorCommandCompletedUtc { get; set; }
    public string DoorCommandError { get; set; } = "";
}

public class PlateEvent
{
    public int Id { get; set; }
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
    public string PlateText { get; set; } = "";
    public string CameraId { get; set; } = "";
    public double Score { get; set; }
    public string Category { get; set; } = "Normal"; // Normal, VIP, Blacklist
    public string Decision { get; set; } = "Observed"; // Stored audit value, not access authorization
    public string Direction { get; set; } = "Entry"; // Entry, Exit (from the camera's configured direction)
    public string? ClipFile { get; set; }
    // Empty for legacy/unidentified writers; never backfill from text/time/decision.
    public string ObservationSource { get; set; } = "";
    // Exact published basename; legacy evidence is never guessed from timestamp/text.
    public string? CropFile { get; set; }
    public string CropStatus { get; set; } = "Unrecorded";

    /// <summary>SEC-1 retention: when the sweep deleted the crop or clip (CropStatus 'Expired').</summary>
    public DateTime? EvidenceExpiredUtc { get; set; }
}

public class DeviceHealth
{
    public int Id { get; set; }
    public string DeviceId { get; set; } = "";
    public string DeviceType { get; set; } = ""; // Camera, RFIDReader, DoorController, Service
    public bool IsOnline { get; set; }
    public double? Fps { get; set; }
    public string? Resolution { get; set; }

    /// <summary>
    /// Cumulative reconnect count reported by the worker. Null means the
    /// producer does not expose this metric (for example Web service rows).
    /// </summary>
    public int? ReconnectCount { get; set; }

    /// <summary>
    /// Empty frame reads observed during the most recent heartbeat window.
    /// Null means the metric is not applicable to this device type.
    /// </summary>
    public int? EmptyReads { get; set; }

    /// <summary>
    /// Short non-secret operational context, e.g. "Configured" or
    /// "No shared key". Never store RTSP credentials or secret values here.
    /// </summary>
    public string? Details { get; set; }

    public DateTime LastSeenUtc { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// OPS-2c: when the camera last delivered a frame (cameras only). The outage
    /// clock starts here, so a Worker restart keeps it. A save with null keeps the
    /// stored value; null on read means no frame was ever recorded.
    /// </summary>
    public DateTime? LastFrameUtc { get; set; }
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
/// A durable visitor request and pass. Host identity is linked by stable
/// PersonId while name/registration number are retained as historical
/// snapshots. Approval, pass and physical-visit states are deliberately
/// separate so a revoked/expired pass never falsely implies checkout.
/// All timestamps are UTC; DTOs localize for display.
/// </summary>
public class Visitor
{
    public int Id { get; set; }
    public string PassId { get; set; } = "";
    public string PassCode { get; set; } = "";
    public string PassType { get; set; } = "Barcode"; // Barcode | QR | RFID
    public string PassStatus { get; set; } = "Not Issued";
    public string ApprovalStatus { get; set; } = "Pending";
    public string Status { get; set; } = "Expected";

    public string Name { get; set; } = "";
    public string Cnic { get; set; } = "";
    public string Phone { get; set; } = "";
    public string Organization { get; set; } = "";
    public string Purpose { get; set; } = "";

    public int? HostPersonId { get; set; }
    public string HostRegistrationNo { get; set; } = "";
    public string HostName { get; set; } = "";
    public string HostDepartment { get; set; } = "";
    public string Destination { get; set; } = "";
    public string AllowedArea { get; set; } = "";
    public string Gate { get; set; } = "";

    public int ValidHours { get; set; } = 4;
    public DateTime? ExpectedAtUtc { get; set; }
    public DateTime? ValidFromUtc { get; set; }
    public DateTime? ValidUntilUtc { get; set; }
    public DateTime? CheckInUtc { get; set; }
    public DateTime? CheckOutUtc { get; set; }

    public string ApprovedBy { get; set; } = "";
    public DateTime? ApprovedUtc { get; set; }
    public string RejectedBy { get; set; } = "";
    public DateTime? RejectedUtc { get; set; }
    public string RevokedBy { get; set; } = "";
    public DateTime? RevokedUtc { get; set; }
    public string DecisionNote { get; set; } = "";

    /// <summary>Optimistic concurrency token incremented on every update.</summary>
    public int Version { get; set; } = 1;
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

    /// <summary>SEC-1 (D12): the plate event a plate alert was raised for, so an incident holds its crop and clip.</summary>
    public int? PlateEventId { get; set; }
}

/// <summary>
/// A formal security case created from one or more alerts/events. Unlike
/// an Alert (a detection), an Incident is an owned investigation with a
/// lifecycle, assignee, notes and related records. Evidence retention
/// hold is added separately in P4b; P4a only stores the case foundation.
/// </summary>
public class Incident
{
    public int Id { get; set; }
    public string IncidentNumber { get; set; } = "";
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public string Category { get; set; } = "Other";
    public string Severity { get; set; } = "Medium";
    public string Status { get; set; } = "New";
    public string AssignedTo { get; set; } = "";
    public string CreatedBy { get; set; } = "";
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime? ResolvedUtc { get; set; }
    public string ResolutionSummary { get; set; } = "";
}

/// <summary>
/// Flexible relationship between an incident and a source record.
/// ReferenceId is used for database entities; ReferenceKey is used for
/// values such as a vehicle plate or camera name.
/// </summary>
public class IncidentLink
{
    public int Id { get; set; }
    public int IncidentId { get; set; }
    public string LinkType { get; set; } = "";
    public int ReferenceId { get; set; }
    public string ReferenceKey { get; set; } = "";
    public string DisplayLabel { get; set; } = "";
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>One human or system timeline entry on an incident.</summary>
public class IncidentNote
{
    public int Id { get; set; }
    public int IncidentId { get; set; }
    public string NoteType { get; set; } = "Comment";
    public string Text { get; set; } = "";
    public string CreatedBy { get; set; } = "";
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// One exact evidence file preserved for an incident. StorageArea and
/// FileName are portable references into the worker data folders; no
/// absolute machine path is stored. Pending and Held rows are active
/// retention holds. Released rows remain in the audit timeline but no
/// longer prevent retention deletion.
/// </summary>
public class IncidentEvidence
{
    public int Id { get; set; }
    public int IncidentId { get; set; }
    public string EvidenceType { get; set; } = "Snapshot";
    public string StorageArea { get; set; } = "Snapshots";
    public string FileName { get; set; } = "";
    public string SourceType { get; set; } = "";
    public int SourceId { get; set; }
    public string DisplayName { get; set; } = "";
    public string Status { get; set; } = "Pending"; // Pending | Held | Released
    public string Sha256 { get; set; } = "";
    public long FileSizeBytes { get; set; }
    public string HoldReason { get; set; } = "";
    public string HeldBy { get; set; } = "";
    public DateTime HeldUtc { get; set; } = DateTime.UtcNow;
    public string ReleasedBy { get; set; } = "";
    public DateTime? ReleasedUtc { get; set; }
    public string ReleaseReason { get; set; } = "";
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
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

    /// <summary>Stream URL WITHOUT credentials, or a USB device index (SEC-1).</summary>
    public string Source { get; set; } = "";

    /// <summary>
    /// SEC-1: the URL userinfo, protected ("enc:v1:..."), or empty. Never shown,
    /// logged or put on a DTO; composed back into the URL only at connect/test time.
    /// </summary>
    public string SourceCredential { get; set; } = "";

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

/// <summary>
/// One reusable access rule assigned to a person, department, person type,
/// or visitor record. Profiles are additive: any applicable active profile
/// may grant the requested target, but an explicit blackout or an expired
/// profile can never grant. Enforcement becomes active when the first enabled
/// profile exists; before that the system remains migration-compatible and
/// the admin UI displays a clear warning.
/// </summary>
public class AccessProfile
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public string SubjectType { get; set; } = "Person"; // Person | Department | PersonType | Visitor
    public int? SubjectId { get; set; }
    public string SubjectKey { get; set; } = "";
    public DateTime? ValidFromUtc { get; set; }
    public DateTime? ValidUntilUtc { get; set; }
    public int Priority { get; set; } = 100;
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
}

public class AccessProfileTarget
{
    public int Id { get; set; }
    public int AccessProfileId { get; set; }
    public string TargetType { get; set; } = "AccessPoint"; // AccessPoint | RestrictedArea
    public string TargetKey { get; set; } = "";
}

public class AccessScheduleWindow
{
    public int Id { get; set; }
    public int AccessProfileId { get; set; }
    public int DayOfWeek { get; set; }
    public int StartMinute { get; set; }
    public int EndMinute { get; set; }
}

public class AccessBlackoutDate
{
    public int Id { get; set; }
    public int AccessProfileId { get; set; }
    public DateTime DateUtc { get; set; }
    public string Reason { get; set; } = "";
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
    public string RuleKey { get; set; } = ""; // BlacklistFace, BlacklistPlate, CameraOffline, SpoofAttempt, WorkerStale, DashboardUnreachable
    public string DisplayName { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public string Recipients { get; set; } = ""; // "a@x; b@y"
    public int CooldownMinutes { get; set; } = 10;
    public int ThresholdMinutes { get; set; } // CameraOffline, WorkerStale, DashboardUnreachable (OPS-2c); 0 elsewhere
}

public class NotificationRecord
{
    public int Id { get; set; }
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
    public string RuleKey { get; set; } = "";
    public string Subject { get; set; } = "";
    public string Channel { get; set; } = "";
    public string Status { get; set; } = ""; // Pending, Processing, Sent, Failed
    public string? Error { get; set; }

    // Durable delivery payload and retry state.
    public string Recipients { get; set; } = "";
    public string Body { get; set; } = "";
    public int AttemptCount { get; set; }
    public DateTime? NextAttemptUtc { get; set; }

    // P6a multi-worker hardening. IdempotencyKey is the canonical logical
    // message identity used by the database cooldown gate. A worker must
    // atomically claim a row before sending it; the expiring lease lets a
    // different worker recover a process that died mid-attempt.
    public string IdempotencyKey { get; set; } = "";
    public string? LeaseOwner { get; set; }
    public DateTime? LeaseExpiresUtc { get; set; }
    public DateTime? LastAttemptUtc { get; set; }
    public string? FailureKind { get; set; } // Transient, Permanent, TransientExhausted
    public DateTime? CompletedUtc { get; set; }

    // Populated only by claim operations; not stored as a column.
    public bool LeaseRecovered { get; set; }
}

public sealed record NotificationEnqueueResult(int NotificationId, bool Created);

public class NotificationDeliveryAttempt
{
    public int Id { get; set; }
    public int NotificationId { get; set; }
    public int AttemptNumber { get; set; }
    public DateTime StartedUtc { get; set; }
    public DateTime CompletedUtc { get; set; }
    public string WorkerId { get; set; } = "";
    public string Outcome { get; set; } = ""; // Sent, RetryScheduled, PermanentFailure, Exhausted
    public string? FailureKind { get; set; }
    public string? Error { get; set; }
    public bool LeaseRecovered { get; set; }
}
