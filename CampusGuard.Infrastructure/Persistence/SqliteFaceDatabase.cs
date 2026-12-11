using CampusGuard.Core.Application.Audit;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using System.Text.Json;
using System.Globalization;

namespace CampusGuard.Infrastructure.Persistence;

public class SqliteFaceDatabase : IFaceDatabase, IDisposable
{
    private readonly ILogger<SqliteFaceDatabase> _logger;
    private readonly SqliteConnection? _connection;
    private readonly string _dbFilePath = "";
    private readonly object _sync = new();

    public bool IsAvailable => _connection != null;

    private const string SchemaSql = @"
-- 1. AI Models
CREATE TABLE IF NOT EXISTS AI_Models (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    Name TEXT NOT NULL UNIQUE,
    Type TEXT NOT NULL,
    Version TEXT NOT NULL,
    Dimension INTEGER NOT NULL,
    AcceptThreshold REAL NOT NULL,
    ReviewThreshold REAL NOT NULL,
    IsActive INTEGER NOT NULL DEFAULT 1,
    CreatedUtc TEXT NOT NULL);

-- 2. Persons
CREATE TABLE IF NOT EXISTS Persons (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    RegistrationNo TEXT NOT NULL UNIQUE,
    Name TEXT NOT NULL,
    PersonType TEXT NOT NULL,
    CampusId INTEGER NOT NULL,
    DepartmentId INTEGER NOT NULL,
    Status TEXT NOT NULL DEFAULT 'Active',
    ValidFrom TEXT NOT NULL,
    ValidTo TEXT NOT NULL,
    CreatedUtc TEXT NOT NULL);

-- 3. Face Profiles
CREATE TABLE IF NOT EXISTS FaceProfiles (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    PersonId INTEGER NOT NULL REFERENCES Persons(Id) ON DELETE CASCADE,
    EnrollQualityScore REAL NOT NULL,
    IsDefault INTEGER NOT NULL DEFAULT 1,
    CreatedUtc TEXT NOT NULL);

-- 4. Face Embeddings
CREATE TABLE IF NOT EXISTS FaceEmbeddings (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    ProfileId INTEGER NOT NULL REFERENCES FaceProfiles(Id) ON DELETE CASCADE,
    ModelId INTEGER NOT NULL REFERENCES AI_Models(Id),
    SourceFile TEXT NOT NULL,
    FileSha256 TEXT NOT NULL,
    Embedding BLOB NOT NULL,
    CreatedUtc TEXT NOT NULL);

-- 5. Unknown Persons
CREATE TABLE IF NOT EXISTS UnknownPersons (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    FirstSeenUtc TEXT NOT NULL,
    LastSeenUtc TEXT NOT NULL,
    SeenCount INTEGER NOT NULL DEFAULT 1,
    BestSnapshotFile TEXT NOT NULL,
    CameraId TEXT NOT NULL DEFAULT '',
    Status TEXT NOT NULL DEFAULT 'New',
    Note TEXT NOT NULL DEFAULT '',
    ReviewedBy TEXT NULL,
    ReviewedUtc TEXT NULL,
    EnrolledPersonId INTEGER NULL);

-- 5b. Plate Watchlist (ANPR) - P2d
CREATE TABLE IF NOT EXISTS PlateWatchlist (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    Plate TEXT NOT NULL,
    PlateKey TEXT NOT NULL UNIQUE,
    Category TEXT NOT NULL,
    Notes TEXT NULL,
    CreatedBy TEXT NOT NULL DEFAULT '',
    CreatedUtc TEXT NOT NULL);

-- 5c. Registered Vehicles - U14.3
CREATE TABLE IF NOT EXISTS RegisteredVehicles (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    Plate TEXT NOT NULL,
    PlateKey TEXT NOT NULL UNIQUE,
    OwnershipType TEXT NOT NULL,
    OwnerPersonId INTEGER NULL REFERENCES Persons(Id) ON DELETE SET NULL,
    Department TEXT NOT NULL DEFAULT '',
    VehicleType TEXT NOT NULL DEFAULT 'Car',
    MakeModel TEXT NOT NULL DEFAULT '',
    Color TEXT NOT NULL DEFAULT '',
    RegistrationNumber TEXT NOT NULL DEFAULT '',
    ValidFromUtc TEXT NOT NULL,
    ValidUntilUtc TEXT NOT NULL,
    Status TEXT NOT NULL DEFAULT 'Active',
    SecurityCategory TEXT NOT NULL DEFAULT 'Normal',
    AllowedGates TEXT NOT NULL DEFAULT '',
    Notes TEXT NOT NULL DEFAULT '',
    CreatedBy TEXT NOT NULL DEFAULT '',
    CreatedUtc TEXT NOT NULL,
    UpdatedBy TEXT NOT NULL DEFAULT '',
    UpdatedUtc TEXT NOT NULL);

CREATE INDEX IF NOT EXISTS IX_RegisteredVehicles_Status
    ON RegisteredVehicles(Status, ValidUntilUtc);
CREATE INDEX IF NOT EXISTS IX_RegisteredVehicles_OwnerPersonId
    ON RegisteredVehicles(OwnerPersonId);

-- 6. Access Logs
CREATE TABLE IF NOT EXISTS AccessLogs (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    TimestampUtc TEXT NOT NULL,
    PersonId INTEGER REFERENCES Persons(Id),
    UnknownPersonId INTEGER REFERENCES UnknownPersons(Id),
    CameraId TEXT NOT NULL,
    Similarity REAL NOT NULL,
    IsMatch INTEGER NOT NULL,
    Direction TEXT NOT NULL,
    LivenessVerified INTEGER NOT NULL DEFAULT 0,
    LivenessScore REAL NULL,
    Decision TEXT NOT NULL,
    Category TEXT NOT NULL DEFAULT 'Normal',
    ClipFile TEXT NULL,
    EventClassification TEXT NOT NULL DEFAULT 'Observation',
    VerificationLevel TEXT NOT NULL DEFAULT 'Unverified',
    RelatedEventId INTEGER NULL,
    IsSimulated INTEGER NOT NULL DEFAULT 0,
    SnapshotFile TEXT NULL);

-- P8a. Durable atomic card/face correlation and one-shot door command state.
CREATE TABLE IF NOT EXISTS AccessCorrelations (
    AccessLogId INTEGER PRIMARY KEY REFERENCES AccessLogs(Id),
    ReplayKey TEXT NOT NULL UNIQUE,
    CredentialReference TEXT NOT NULL DEFAULT '',
    CredentialPersonId INTEGER NULL,
    VisitorId INTEGER NULL,
    AccessPointId TEXT NOT NULL,
    FaceVerificationRequired INTEGER NOT NULL DEFAULT 0,
    State TEXT NOT NULL,
    StartedUtc TEXT NOT NULL,
    ExpiresUtc TEXT NULL,
    CompletedUtc TEXT NULL,
    FaceObservationId INTEGER NULL,
    FacePersonId INTEGER NULL,
    FaceCameraId TEXT NOT NULL DEFAULT '',
    Reason TEXT NOT NULL DEFAULT '',
    Version INTEGER NOT NULL DEFAULT 1,
    DoorControllerId TEXT NOT NULL DEFAULT '',
    DoorCommandState TEXT NOT NULL DEFAULT 'NotRequested',
    DoorCommandToken TEXT NOT NULL DEFAULT '',
    DoorCommandClaimedUtc TEXT NULL,
    DoorCommandCompletedUtc TEXT NULL,
    DoorCommandError TEXT NOT NULL DEFAULT '');

CREATE INDEX IF NOT EXISTS IX_AccessCorrelations_StateExpiry
    ON AccessCorrelations(State, ExpiresUtc);
CREATE INDEX IF NOT EXISTS IX_AccessCorrelations_AccessPoint
    ON AccessCorrelations(AccessPointId, State);
CREATE UNIQUE INDEX IF NOT EXISTS UX_AccessCorrelations_FaceObservation
    ON AccessCorrelations(FaceObservationId)
    WHERE FaceObservationId IS NOT NULL;

-- 7. Device Health
CREATE TABLE IF NOT EXISTS DeviceHealth (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    DeviceId TEXT NOT NULL UNIQUE,
    DeviceType TEXT NOT NULL,
    IsOnline INTEGER NOT NULL,
    Fps REAL NULL,
    Resolution TEXT NULL,
    ReconnectCount INTEGER NULL,
    EmptyReads INTEGER NULL,
    Details TEXT NULL,
    LastSeenUtc TEXT NOT NULL,
    LastFrameUtc TEXT NULL);

-- 8. Watchlists
CREATE TABLE IF NOT EXISTS Watchlists (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    Name TEXT NOT NULL UNIQUE,
    AlertLevel TEXT NOT NULL DEFAULT 'Medium',
    CreatedUtc TEXT NOT NULL);

-- 9. Watchlist Entries
CREATE TABLE IF NOT EXISTS WatchlistEntries (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    WatchlistId INTEGER NOT NULL REFERENCES Watchlists(Id) ON DELETE CASCADE,
    PersonId INTEGER NOT NULL REFERENCES Persons(Id) ON DELETE CASCADE,
    Notes TEXT NULL);

-- 10. Alerts
CREATE TABLE IF NOT EXISTS Alerts (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    TimestampUtc TEXT NOT NULL,
    AlertSource TEXT NOT NULL,
    Message TEXT NOT NULL,
    AlertLevel TEXT NOT NULL,
    IsAcknowledged INTEGER NOT NULL DEFAULT 0,
    AccessLogId INTEGER REFERENCES AccessLogs(Id));

-- 11. Notifications
-- 10b. Incident Management (P4a)
CREATE TABLE IF NOT EXISTS Incidents (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    IncidentNumber TEXT NOT NULL UNIQUE,
    Title TEXT NOT NULL,
    Description TEXT NOT NULL DEFAULT '',
    Category TEXT NOT NULL DEFAULT 'Other',
    Severity TEXT NOT NULL DEFAULT 'Medium',
    Status TEXT NOT NULL DEFAULT 'New',
    AssignedTo TEXT NOT NULL DEFAULT '',
    CreatedBy TEXT NOT NULL DEFAULT '',
    CreatedUtc TEXT NOT NULL,
    UpdatedUtc TEXT NOT NULL,
    ResolvedUtc TEXT NULL,
    ResolutionSummary TEXT NOT NULL DEFAULT '');

CREATE TABLE IF NOT EXISTS IncidentLinks (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    IncidentId INTEGER NOT NULL REFERENCES Incidents(Id) ON DELETE CASCADE,
    LinkType TEXT NOT NULL,
    ReferenceId INTEGER NOT NULL DEFAULT 0,
    ReferenceKey TEXT NOT NULL DEFAULT '',
    DisplayLabel TEXT NOT NULL DEFAULT '',
    CreatedUtc TEXT NOT NULL,
    UNIQUE (IncidentId, LinkType, ReferenceId, ReferenceKey));

CREATE TABLE IF NOT EXISTS IncidentNotes (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    IncidentId INTEGER NOT NULL REFERENCES Incidents(Id) ON DELETE CASCADE,
    NoteType TEXT NOT NULL DEFAULT 'Comment',
    Text TEXT NOT NULL,
    CreatedBy TEXT NOT NULL DEFAULT '',
    CreatedUtc TEXT NOT NULL);

CREATE INDEX IF NOT EXISTS IX_Incidents_UpdatedUtc ON Incidents(UpdatedUtc);
CREATE INDEX IF NOT EXISTS IX_Incidents_Status ON Incidents(Status);
CREATE INDEX IF NOT EXISTS IX_IncidentLinks_IncidentId ON IncidentLinks(IncidentId);
CREATE INDEX IF NOT EXISTS IX_IncidentLinks_Reference ON IncidentLinks(LinkType, ReferenceId, ReferenceKey);
CREATE UNIQUE INDEX IF NOT EXISTS UX_IncidentLinks_Alert ON IncidentLinks(LinkType, ReferenceId) WHERE LinkType = 'Alert' AND ReferenceId > 0;
CREATE INDEX IF NOT EXISTS IX_IncidentNotes_IncidentId ON IncidentNotes(IncidentId);

CREATE TABLE IF NOT EXISTS IncidentEvidence (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    IncidentId INTEGER NOT NULL REFERENCES Incidents(Id) ON DELETE CASCADE,
    EvidenceType TEXT NOT NULL,
    StorageArea TEXT NOT NULL,
    FileName TEXT NOT NULL,
    SourceType TEXT NOT NULL DEFAULT '',
    SourceId INTEGER NOT NULL DEFAULT 0,
    DisplayName TEXT NOT NULL DEFAULT '',
    Status TEXT NOT NULL DEFAULT 'Pending',
    Sha256 TEXT NOT NULL DEFAULT '',
    FileSizeBytes INTEGER NOT NULL DEFAULT 0,
    HoldReason TEXT NOT NULL DEFAULT '',
    HeldBy TEXT NOT NULL DEFAULT '',
    HeldUtc TEXT NOT NULL,
    ReleasedBy TEXT NOT NULL DEFAULT '',
    ReleasedUtc TEXT NULL,
    ReleaseReason TEXT NOT NULL DEFAULT '',
    CreatedUtc TEXT NOT NULL,
    UpdatedUtc TEXT NOT NULL,
    UNIQUE (IncidentId, StorageArea, FileName));
CREATE INDEX IF NOT EXISTS IX_IncidentEvidence_IncidentId ON IncidentEvidence(IncidentId);
CREATE INDEX IF NOT EXISTS IX_IncidentEvidence_Active ON IncidentEvidence(Status, StorageArea, FileName);

CREATE TABLE IF NOT EXISTS Notifications (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    AlertId INTEGER NOT NULL REFERENCES Alerts(Id) ON DELETE CASCADE,
    Channel TEXT NOT NULL,
    Recipient TEXT NOT NULL,
    Status TEXT NOT NULL,
    SentUtc TEXT NULL,
    ErrorMessage TEXT NULL);

-- 12. Transactional Outbox
CREATE TABLE IF NOT EXISTS OutboxMessages (
    Id TEXT PRIMARY KEY,
    Type TEXT NOT NULL,
    Content TEXT NOT NULL,
    CreatedUtc TEXT NOT NULL,
    ProcessedUtc TEXT NULL,
    Error TEXT NULL);

-- 13. Plate Events (ANPR)
CREATE TABLE IF NOT EXISTS PlateEvents (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    TimestampUtc TEXT NOT NULL,
    PlateText TEXT NOT NULL,
    CameraId TEXT NOT NULL,
    Score REAL NOT NULL,
    Category TEXT NOT NULL DEFAULT 'Normal',
    Decision TEXT NOT NULL,
    Direction TEXT NOT NULL DEFAULT 'Entry',
    ClipFile TEXT NULL);

-- 14. Cameras
CREATE TABLE IF NOT EXISTS Cameras (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    Name TEXT NOT NULL,
    Source TEXT NOT NULL,
    SourceCredential TEXT NOT NULL DEFAULT '',
    Enabled INTEGER NOT NULL,
    ShowPreview INTEGER NOT NULL,
    Direction TEXT NOT NULL,
    Purpose TEXT NOT NULL,
    OperationalPurpose TEXT NOT NULL DEFAULT 'Observation',
    IsEntryExitSource INTEGER NOT NULL DEFAULT 0,
    AssociatedAccessPointId TEXT NOT NULL DEFAULT '',
    DoorControllerId TEXT NOT NULL DEFAULT '',
    RestrictedAreaId INTEGER NULL);

-- Restricted zones: default-deny areas with explicit member lists.
CREATE TABLE IF NOT EXISTS RestrictedAreas (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    Name TEXT NOT NULL,
    Description TEXT NOT NULL DEFAULT '',
    Enabled INTEGER NOT NULL DEFAULT 1);

CREATE TABLE IF NOT EXISTS RestrictedAreaMembers (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    AreaId INTEGER NOT NULL REFERENCES RestrictedAreas(Id),
    PersonId INTEGER NOT NULL REFERENCES Persons(Id));

CREATE INDEX IF NOT EXISTS IX_RestrictedAreaMembers_AreaId ON RestrictedAreaMembers(AreaId);

-- P10a. Reusable access profiles, targets, weekly schedules and blackout dates.
CREATE TABLE IF NOT EXISTS AccessProfiles (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    Name TEXT NOT NULL,
    Description TEXT NOT NULL DEFAULT '',
    Enabled INTEGER NOT NULL DEFAULT 1,
    SubjectType TEXT NOT NULL,
    SubjectId INTEGER NULL,
    SubjectKey TEXT NOT NULL DEFAULT '',
    ValidFromUtc TEXT NULL,
    ValidUntilUtc TEXT NULL,
    Priority INTEGER NOT NULL DEFAULT 100,
    CreatedUtc TEXT NOT NULL,
    UpdatedUtc TEXT NOT NULL);

CREATE TABLE IF NOT EXISTS AccessProfileTargets (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    AccessProfileId INTEGER NOT NULL REFERENCES AccessProfiles(Id),
    TargetType TEXT NOT NULL,
    TargetKey TEXT NOT NULL,
    UNIQUE (AccessProfileId, TargetType, TargetKey));

CREATE TABLE IF NOT EXISTS AccessScheduleWindows (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    AccessProfileId INTEGER NOT NULL REFERENCES AccessProfiles(Id),
    DayOfWeek INTEGER NOT NULL,
    StartMinute INTEGER NOT NULL,
    EndMinute INTEGER NOT NULL,
    UNIQUE (AccessProfileId, DayOfWeek, StartMinute, EndMinute));

CREATE TABLE IF NOT EXISTS AccessBlackoutDates (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    AccessProfileId INTEGER NOT NULL REFERENCES AccessProfiles(Id),
    DateUtc TEXT NOT NULL,
    Reason TEXT NOT NULL DEFAULT '',
    UNIQUE (AccessProfileId, DateUtc));

CREATE INDEX IF NOT EXISTS IX_AccessProfiles_Subject ON AccessProfiles(Enabled, SubjectType, SubjectId, SubjectKey);
CREATE INDEX IF NOT EXISTS IX_AccessProfileTargets_Target ON AccessProfileTargets(TargetType, TargetKey);
CREATE INDEX IF NOT EXISTS IX_AccessScheduleWindows_Profile ON AccessScheduleWindows(AccessProfileId, DayOfWeek);
CREATE INDEX IF NOT EXISTS IX_AccessBlackoutDates_Profile ON AccessBlackoutDates(AccessProfileId, DateUtc);

-- 15. Users
-- Alert notification rules (dashboard-managed; appsettings seeds)
CREATE TABLE IF NOT EXISTS AlertRules (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    RuleKey TEXT NOT NULL,
    DisplayName TEXT NOT NULL,
    Enabled INTEGER NOT NULL DEFAULT 1,
    Recipients TEXT NOT NULL DEFAULT '',
    CooldownMinutes INTEGER NOT NULL DEFAULT 10,
    ThresholdMinutes INTEGER NOT NULL DEFAULT 0);

-- Notification delivery history
CREATE TABLE IF NOT EXISTS NotificationLog (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    TimestampUtc TEXT NOT NULL,
    RuleKey TEXT NOT NULL,
    Subject TEXT NOT NULL,
    Channel TEXT NOT NULL,
    Status TEXT NOT NULL,
    Error TEXT NULL,
    Recipients TEXT NOT NULL DEFAULT '',
    Body TEXT NOT NULL DEFAULT '',
    AttemptCount INTEGER NOT NULL DEFAULT 0,
    NextAttemptUtc TEXT NULL,
    IdempotencyKey TEXT NOT NULL DEFAULT '',
    LeaseOwner TEXT NULL,
    LeaseExpiresUtc TEXT NULL,
    LastAttemptUtc TEXT NULL,
    FailureKind TEXT NULL,
    CompletedUtc TEXT NULL);

CREATE TABLE IF NOT EXISTS NotificationDeliveryAttempts (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    NotificationId INTEGER NOT NULL,
    AttemptNumber INTEGER NOT NULL,
    StartedUtc TEXT NOT NULL,
    CompletedUtc TEXT NOT NULL,
    WorkerId TEXT NOT NULL,
    Outcome TEXT NOT NULL,
    FailureKind TEXT NULL,
    Error TEXT NULL,
    LeaseRecovered INTEGER NOT NULL DEFAULT 0);

CREATE TABLE IF NOT EXISTS Users (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    Username TEXT NOT NULL UNIQUE,
    PasswordHash TEXT NOT NULL,
    DisplayName TEXT NOT NULL,
    Role TEXT NOT NULL,
    IsActive INTEGER NOT NULL,
    MustChangePassword INTEGER NOT NULL,
    CreatedUtc TEXT NOT NULL,
    LastLoginUtc TEXT NULL);

-- 16. User Camera Assignments (Sub Control Room scope; keys on the
--     camera NAME string, matching AccessLogs/PlateEvents.CameraId)
CREATE TABLE IF NOT EXISTS UserCameras (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    UserId INTEGER NOT NULL REFERENCES Users(Id) ON DELETE CASCADE,
    CameraName TEXT NOT NULL,
    UNIQUE (UserId, CameraName));

-- 17. User Person Assignments (Sub Control Room scope)
CREATE TABLE IF NOT EXISTS UserPersons (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    UserId INTEGER NOT NULL REFERENCES Users(Id) ON DELETE CASCADE,
    PersonId INTEGER NOT NULL REFERENCES Persons(Id) ON DELETE CASCADE,
    UNIQUE (UserId, PersonId));

-- 18. Audit Trail (dashboard/admin actions - who did what)
CREATE TABLE IF NOT EXISTS AuditLogs (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    TimestampUtc TEXT NOT NULL,
    Username TEXT NOT NULL,
    Action TEXT NOT NULL,
    Target TEXT NOT NULL DEFAULT '',
    Details TEXT NOT NULL DEFAULT '');

-- SEC-1: the audit trail is append-only. The application has no update or
-- delete path; these triggers make the database refuse one as well.
CREATE TRIGGER IF NOT EXISTS AuditLogs_NoUpdate BEFORE UPDATE ON AuditLogs
BEGIN SELECT RAISE(ABORT, 'AuditLogs is append-only'); END;
CREATE TRIGGER IF NOT EXISTS AuditLogs_NoDelete BEFORE DELETE ON AuditLogs
BEGIN SELECT RAISE(ABORT, 'AuditLogs is append-only'); END;

-- Physical access credentials (P1): one row per card/fob; CredentialId
-- is the value the reader transmits. PersonId is soft (no FK) so person
-- deletion never breaks; an orphaned credential can never grant.
CREATE TABLE IF NOT EXISTS Credentials (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    CredentialId TEXT NOT NULL UNIQUE,
    Type TEXT NOT NULL DEFAULT 'RfidCard',
    PersonId INTEGER NULL,
    Status TEXT NOT NULL DEFAULT 'Active',
    ValidFrom TEXT NOT NULL,
    ValidTo TEXT NOT NULL,
    Notes TEXT NOT NULL DEFAULT '',
    CreatedUtc TEXT NOT NULL);

-- Visitor passes (P2a): database-backed reception desk ledger,
-- replacing the old in-memory session list. Times stored UTC ISO-8601.
CREATE TABLE IF NOT EXISTS Visitors (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    PassId TEXT NOT NULL UNIQUE,
    PassCode TEXT NOT NULL DEFAULT '',
    PassType TEXT NOT NULL DEFAULT 'Barcode',
    PassStatus TEXT NOT NULL DEFAULT 'Not Issued',
    ApprovalStatus TEXT NOT NULL DEFAULT 'Pending',
    Name TEXT NOT NULL,
    Cnic TEXT NOT NULL,
    Phone TEXT NOT NULL DEFAULT '',
    Organization TEXT NOT NULL DEFAULT '',
    Purpose TEXT NOT NULL DEFAULT '',
    HostPersonId INTEGER NULL,
    HostRegistrationNo TEXT NOT NULL DEFAULT '',
    HostName TEXT NOT NULL DEFAULT '',
    HostDepartment TEXT NOT NULL DEFAULT '',
    Destination TEXT NOT NULL DEFAULT '',
    AllowedArea TEXT NOT NULL DEFAULT '',
    Gate TEXT NOT NULL DEFAULT '',
    Status TEXT NOT NULL DEFAULT 'Expected',
    ValidHours INTEGER NOT NULL DEFAULT 4,
    ExpectedAtUtc TEXT NULL,
    ValidFromUtc TEXT NULL,
    CheckInUtc TEXT NULL,
    CheckOutUtc TEXT NULL,
    ValidUntilUtc TEXT NULL,
    ApprovedBy TEXT NOT NULL DEFAULT '',
    ApprovedUtc TEXT NULL,
    RejectedBy TEXT NOT NULL DEFAULT '',
    RejectedUtc TEXT NULL,
    RevokedBy TEXT NOT NULL DEFAULT '',
    RevokedUtc TEXT NULL,
    DecisionNote TEXT NOT NULL DEFAULT '',
    Version INTEGER NOT NULL DEFAULT 1,
    CreatedUtc TEXT NOT NULL);

-- Secondary indexes (audit F8). Without these, every Reports/Attendance
-- date-range query and person-history lookup is a full table scan that
-- degrades linearly as AccessLogs/PlateEvents grow (a busy gate writes
-- thousands of rows a day). IF NOT EXISTS keeps this idempotent - the
-- schema block runs on every start, existing databases pick them up
-- automatically on the next launch.
CREATE INDEX IF NOT EXISTS IX_AccessLogs_TimestampUtc ON AccessLogs(TimestampUtc);
CREATE INDEX IF NOT EXISTS IX_AccessLogs_PersonId ON AccessLogs(PersonId);
CREATE INDEX IF NOT EXISTS IX_PlateEvents_TimestampUtc ON PlateEvents(TimestampUtc);
CREATE INDEX IF NOT EXISTS IX_FaceEmbeddings_ProfileId ON FaceEmbeddings(ProfileId);
CREATE INDEX IF NOT EXISTS IX_WatchlistEntries_PersonId ON WatchlistEntries(PersonId);
";

    public SqliteFaceDatabase(ILogger<SqliteFaceDatabase> logger, string dbPath)
    {
        _logger = logger;

        dbPath = Common.PortablePath.Resolve(dbPath, logger);

        if (!Path.IsPathRooted(dbPath))
            dbPath = Path.Combine(AppContext.BaseDirectory, dbPath);

        _dbFilePath = dbPath;

        try
        {
            string? dir = Path.GetDirectoryName(dbPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            _connection = new SqliteConnection($"Data Source={dbPath};Cache=Shared;");
            _connection.Open();

            // Set WAL and enable Foreign Keys
            using (var cmd = _connection.CreateCommand())
            {
                cmd.CommandText =
                    "PRAGMA journal_mode = WAL; " +
                    "PRAGMA busy_timeout = 5000; " +   // REAL lock-wait fix (verified: connstring timeout kw is a no-op)
                    "PRAGMA foreign_keys = ON; " +
                    // SEC-1: zero deleted content instead of leaving it in free
                    // space (replaced camera credentials, deleted biometric rows).
                    "PRAGMA secure_delete = ON;";
                cmd.ExecuteNonQuery();
            }

            // Create normalized schema tables
            using (var cmd = _connection.CreateCommand())
            {
                cmd.CommandText = SchemaSql + ObservationAlertStore.SqliteSchema + ObservationAlertRecoveryStore.SqliteSchema + RecognitionObservationStore.SqliteSchema + PlateObservationStore.SqliteSchema + FaceTemplateSourceStore.SqliteSchema + GalleryScanStateStore.SqliteSchema;
                cmd.ExecuteNonQuery();
            }

            SeedInitialData();
            MigrateLegacyData();
            EnsureColumn("AccessLogs", "Category",
                "Category TEXT NOT NULL DEFAULT 'Normal'");
            EnsureColumn("PlateEvents", "Direction",
                "Direction TEXT NOT NULL DEFAULT 'Entry'");
            EnsureColumn("PlateEvents", "CropFile", "CropFile TEXT NULL");
            EnsureColumn("PlateEvents", "CropStatus", "CropStatus TEXT NOT NULL DEFAULT 'Unrecorded'");
            EnsureColumn("PlateEvents", "ObservationSource",
                "ObservationSource TEXT NOT NULL DEFAULT ''");
            // NOTE: the definition string MUST include the column name -
            // EnsureColumn executes "ALTER TABLE x ADD COLUMN {definition}".
            // (Hotfix: the first cut omitted the names, which made the
            // ALTER a syntax error on existing databases, the constructor
            // caught it and nulled the connection, and every DB call in
            // BOTH apps went silently empty.)
            EnsureColumn("AccessLogs", "EventClassification",
                "EventClassification TEXT NOT NULL DEFAULT 'Observation'");
            EnsureColumn("AccessLogs", "VerificationLevel",
                "VerificationLevel TEXT NOT NULL DEFAULT 'Unverified'");
            EnsureColumn("Cameras", "OperationalPurpose",
                "OperationalPurpose TEXT NOT NULL DEFAULT 'Observation'");
            EnsureColumn("Cameras", "IsEntryExitSource",
                "IsEntryExitSource INTEGER NOT NULL DEFAULT 0");
            EnsureColumn("AccessLogs", "RelatedEventId",
                "RelatedEventId INTEGER NULL");
            EnsureColumn("AccessLogs", "IsSimulated",
                "IsSimulated INTEGER NOT NULL DEFAULT 0");
            EnsureColumn("Cameras", "AssociatedAccessPointId",
                "AssociatedAccessPointId TEXT NOT NULL DEFAULT ''");
            EnsureColumn("Cameras", "DoorControllerId",
                "DoorControllerId TEXT NOT NULL DEFAULT ''");
            EnsureColumn("Cameras", "RestrictedAreaId",
                "RestrictedAreaId INTEGER NULL");
            EnsureColumn("Cameras", "SourceCredential",
                "SourceCredential TEXT NOT NULL DEFAULT ''");
            EnsureColumn("AccessLogs", "SnapshotFile",
                "SnapshotFile TEXT NULL");
            EnsureColumn("AccessCorrelations", "VisitorId",
                "VisitorId INTEGER NULL");
            EnsureColumn("UnknownPersons", "CameraId",
                "CameraId TEXT NOT NULL DEFAULT ''");
            EnsureColumn("UnknownPersons", "Status",
                "Status TEXT NOT NULL DEFAULT 'New'");
            EnsureColumn("UnknownPersons", "Note",
                "Note TEXT NOT NULL DEFAULT ''");
            EnsureColumn("UnknownPersons", "ReviewedBy",
                "ReviewedBy TEXT NULL");
            EnsureColumn("UnknownPersons", "ReviewedUtc",
                "ReviewedUtc TEXT NULL");
            EnsureColumn("UnknownPersons", "EnrolledPersonId",
                "EnrolledPersonId INTEGER NULL");
            // SEC-1 retention (D10): rows outlive their evidence files; the
            // sweep clears the pointer and stamps when the file expired.
            EnsureColumn("AccessLogs", "EvidenceExpiredUtc",
                "EvidenceExpiredUtc TEXT NULL");
            EnsureColumn("UnknownPersons", "EvidenceExpiredUtc",
                "EvidenceExpiredUtc TEXT NULL");
            EnsureColumn("PlateEvents", "EvidenceExpiredUtc",
                "EvidenceExpiredUtc TEXT NULL");
            EnsureColumn("Alerts", "PlateEventId",
                "PlateEventId INTEGER NULL");
            BackfillAlertPlateEvents();
            EnsureEvidenceOwnerIndexes();
            EnsureColumn("NotificationLog", "Recipients",
                "Recipients TEXT NOT NULL DEFAULT ''");
            EnsureColumn("NotificationLog", "Body",
                "Body TEXT NOT NULL DEFAULT ''");
            EnsureColumn("NotificationLog", "AttemptCount",
                "AttemptCount INTEGER NOT NULL DEFAULT 0");
            EnsureColumn("NotificationLog", "NextAttemptUtc",
                "NextAttemptUtc TEXT NULL");
            EnsureColumn("NotificationLog", "IdempotencyKey",
                "IdempotencyKey TEXT NOT NULL DEFAULT ''");
            EnsureColumn("NotificationLog", "LeaseOwner",
                "LeaseOwner TEXT NULL");
            EnsureColumn("NotificationLog", "LeaseExpiresUtc",
                "LeaseExpiresUtc TEXT NULL");
            EnsureColumn("NotificationLog", "LastAttemptUtc",
                "LastAttemptUtc TEXT NULL");
            EnsureColumn("NotificationLog", "FailureKind",
                "FailureKind TEXT NULL");
            EnsureColumn("NotificationLog", "CompletedUtc",
                "CompletedUtc TEXT NULL");
            EnsureNotificationOutboxSchema();
            EnsureColumn("DeviceHealth", "ReconnectCount",
                "ReconnectCount INTEGER NULL");
            EnsureColumn("DeviceHealth", "EmptyReads",
                "EmptyReads INTEGER NULL");
            EnsureColumn("DeviceHealth", "Details",
                "Details TEXT NULL");
            // OPS-2c: the camera outage clock survives a Worker restart.
            EnsureColumn("DeviceHealth", "LastFrameUtc",
                "LastFrameUtc TEXT NULL");
            EnsureColumn("Visitors", "PassCode",
                "PassCode TEXT NOT NULL DEFAULT ''");
            EnsureColumn("Visitors", "PassType",
                "PassType TEXT NOT NULL DEFAULT 'Barcode'");
            EnsureColumn("Visitors", "PassStatus",
                "PassStatus TEXT NOT NULL DEFAULT 'Not Issued'");
            EnsureColumn("Visitors", "ApprovalStatus",
                "ApprovalStatus TEXT NOT NULL DEFAULT 'Pending'");
            EnsureColumn("Visitors", "HostPersonId",
                "HostPersonId INTEGER NULL");
            EnsureColumn("Visitors", "HostRegistrationNo",
                "HostRegistrationNo TEXT NOT NULL DEFAULT ''");
            EnsureColumn("Visitors", "AllowedArea",
                "AllowedArea TEXT NOT NULL DEFAULT ''");
            EnsureColumn("Visitors", "ValidFromUtc",
                "ValidFromUtc TEXT NULL");
            EnsureColumn("Visitors", "ApprovedBy",
                "ApprovedBy TEXT NOT NULL DEFAULT ''");
            EnsureColumn("Visitors", "ApprovedUtc",
                "ApprovedUtc TEXT NULL");
            EnsureColumn("Visitors", "RejectedBy",
                "RejectedBy TEXT NOT NULL DEFAULT ''");
            EnsureColumn("Visitors", "RejectedUtc",
                "RejectedUtc TEXT NULL");
            EnsureColumn("Visitors", "RevokedBy",
                "RevokedBy TEXT NOT NULL DEFAULT ''");
            EnsureColumn("Visitors", "RevokedUtc",
                "RevokedUtc TEXT NULL");
            EnsureColumn("Visitors", "DecisionNote",
                "DecisionNote TEXT NOT NULL DEFAULT ''");
            EnsureColumn("Visitors", "Version",
                "Version INTEGER NOT NULL DEFAULT 1");
            EnsureVisitorLifecycleSchema();
            RemoveBrokenMigrationArtifacts();
            FixModelDimensionSeed();
            if (File.Exists(ScrubMarkerPath))
                ScrubFreedPages();
            _logger.LogInformation("CampusGuard SQLite Database initialized: {Path}", dbPath);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to initialize SQLite Database at {Path}", dbPath);
            _connection = null;
        }
    }

    private void EnsureVisitorLifecycleSchema()
    {
        if (_connection == null) return;
        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = @"
UPDATE Visitors
SET ApprovalStatus = CASE
        WHEN ApprovalStatus = '' OR ApprovalStatus = 'Pending' THEN 'Approved'
        ELSE ApprovalStatus END,
    PassStatus = CASE
        WHEN PassStatus = '' OR PassStatus = 'Not Issued' THEN
            CASE Status
                WHEN 'Checked In' THEN 'Active'
                WHEN 'Checked Out' THEN 'Completed'
                ELSE 'Issued' END
        ELSE PassStatus END,
    AllowedArea = CASE WHEN AllowedArea = '' THEN Destination ELSE AllowedArea END,
    ValidFromUtc = CASE
        WHEN ValidFromUtc IS NULL THEN COALESCE(CheckInUtc, ExpectedAtUtc, CreatedUtc)
        ELSE ValidFromUtc END,
    PassCode = CASE
        WHEN PassCode = '' THEN 'LEGACY-' || PassId
        ELSE PassCode END,
    DecisionNote = 'Migrated from legacy visitor ledger.'
WHERE PassCode = '' AND DecisionNote = '';
CREATE UNIQUE INDEX IF NOT EXISTS UX_Visitors_PassCode
    ON Visitors(PassCode) WHERE PassCode <> '';";
            cmd.ExecuteNonQuery();
        }
    }

    private void SeedInitialData()
    {
        lock (_sync)
        {
            // Seed default AI Model configurations if empty
            using var cmd = _connection!.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM AI_Models;";
            long count = Convert.ToInt64(cmd.ExecuteScalar());

            if (count == 0)
            {
                using var insert = _connection.CreateCommand();
                insert.CommandText = @"
INSERT INTO AI_Models (Name, Type, Version, Dimension, AcceptThreshold, ReviewThreshold, IsActive, CreatedUtc)
VALUES ('SFace-2021dec', 'Face', '1.0', 128, 0.50, 0.40, 1, $now);";
                insert.Parameters.AddWithValue("$now", DateTime.UtcNow.ToString("o"));
                insert.ExecuteNonQuery();
            }

            // Seed default watchlists if empty
            cmd.CommandText = "SELECT COUNT(*) FROM Watchlists;";
            count = Convert.ToInt64(cmd.ExecuteScalar());

            if (count == 0)
            {
                using var insert = _connection.CreateCommand();
                insert.CommandText = @"
INSERT INTO Watchlists (Name, AlertLevel, CreatedUtc) VALUES ('VIP', 'Low', $now);
INSERT INTO Watchlists (Name, AlertLevel, CreatedUtc) VALUES ('Blacklist', 'High', $now);";
                insert.Parameters.AddWithValue("$now", DateTime.UtcNow.ToString("o"));
                insert.ExecuteNonQuery();
            }
        }
    }

    /// <summary>
    /// The broken first-cut migration passed name-less definitions, so
    /// SQLite parsed the type keyword as an identifier and created a
    /// junk typeless column literally named "TEXT" (then crashed on the
    /// duplicate at the next call, nulling the connection). The junk is
    /// harmless to data but wrong; drop it where the bundled SQLite
    /// supports DROP COLUMN, otherwise just leave it and log.
    /// </summary>
    private void RemoveBrokenMigrationArtifacts()
    {
        foreach (var (table, junk) in new[]
        {
            ("AccessLogs", "TEXT"), ("AccessLogs", "INTEGER"),
            ("Cameras", "TEXT"), ("Cameras", "INTEGER")
        })
        {
            try
            {
                bool exists = false;
                lock (_sync)
                {
                    using (var check = _connection!.CreateCommand())
                    {
                        check.CommandText = $"PRAGMA table_info({table});";
                        using var reader = check.ExecuteReader();
                        while (reader.Read())
                        {
                            if (string.Equals(reader.GetString(1), junk, StringComparison.Ordinal))
                            { exists = true; break; }
                        }
                    }

                    if (!exists) continue;

                    using var drop = _connection!.CreateCommand();
                    drop.CommandText = $"ALTER TABLE {table} DROP COLUMN \"{junk}\";";
                    drop.ExecuteNonQuery();
                }
                _logger.LogInformation(
                    "Database cleanup: removed junk column {Table}.{Junk} left by the broken migration.",
                    table, junk);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex,
                    "Junk column {Table}.{Junk} could not be dropped (old SQLite?) - harmless, continuing.",
                    table, junk);
            }
        }
    }

    private void EnsureNotificationOutboxSchema()
    {
        lock (_sync)
        {
            using var cmd = _connection!.CreateCommand();
            cmd.CommandText = @"
CREATE TABLE IF NOT EXISTS NotificationDeliveryAttempts (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    NotificationId INTEGER NOT NULL,
    AttemptNumber INTEGER NOT NULL,
    StartedUtc TEXT NOT NULL,
    CompletedUtc TEXT NOT NULL,
    WorkerId TEXT NOT NULL,
    Outcome TEXT NOT NULL,
    FailureKind TEXT NULL,
    Error TEXT NULL,
    LeaseRecovered INTEGER NOT NULL DEFAULT 0);
CREATE INDEX IF NOT EXISTS IX_NotificationLog_Claim
    ON NotificationLog(Status, NextAttemptUtc, LeaseExpiresUtc, Id);
CREATE INDEX IF NOT EXISTS IX_NotificationLog_Idempotency
    ON NotificationLog(IdempotencyKey, TimestampUtc DESC);
CREATE INDEX IF NOT EXISTS IX_NotificationAttempts_Notification
    ON NotificationDeliveryAttempts(NotificationId, Id DESC);";
            cmd.ExecuteNonQuery();
        }
    }

    // SEC-1 3b: FindEvidenceOwners looks evidence files up by name on every
    // scoped download; the file columns are indexed (after the migrations
    // that add SnapshotFile and CropFile to older databases).
    private void EnsureEvidenceOwnerIndexes()
    {
        lock (_sync)
        {
            using var cmd = _connection!.CreateCommand();
            cmd.CommandText = @"
CREATE INDEX IF NOT EXISTS IX_AccessLogs_SnapshotFile ON AccessLogs(SnapshotFile);
CREATE INDEX IF NOT EXISTS IX_AccessLogs_ClipFile ON AccessLogs(ClipFile);
CREATE INDEX IF NOT EXISTS IX_UnknownPersons_BestSnapshotFile ON UnknownPersons(BestSnapshotFile);
CREATE INDEX IF NOT EXISTS IX_PlateEvents_CropFile ON PlateEvents(CropFile);
CREATE INDEX IF NOT EXISTS IX_PlateEvents_ClipFile ON PlateEvents(ClipFile);
CREATE INDEX IF NOT EXISTS IX_AccessLogs_PersonId_CameraId ON AccessLogs(PersonId, CameraId);";
            cmd.ExecuteNonQuery();
        }
    }

    // SEC-1 retention: a plate alert names its plate event, so an incident
    // linked to the alert holds the crop and clip. Older rows get it from the
    // receipts table; idempotent (only rows still NULL are touched).
    private void BackfillAlertPlateEvents()
    {
        lock (_sync)
        {
            using var cmd = _connection!.CreateCommand();
            cmd.CommandText = @"
UPDATE Alerts SET PlateEventId = (SELECT r.PlateEventId FROM PlateObservationReceipts r WHERE r.AlertId = Alerts.Id)
WHERE PlateEventId IS NULL AND Id IN (SELECT AlertId FROM PlateObservationReceipts WHERE AlertId IS NOT NULL);";
            cmd.ExecuteNonQuery();
        }
    }

    private void EnsureColumn(string table, string column, string definition)
    {
        lock (_sync)
        {
            using (var check = _connection!.CreateCommand())
            {
                check.CommandText = $"PRAGMA table_info({table});";

                using var reader = check.ExecuteReader();
                while (reader.Read())
                {
                    if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase))
                        return;
                }
            }

            using var alter = _connection!.CreateCommand();
            alter.CommandText = $"ALTER TABLE {table} ADD COLUMN {definition};";
            alter.ExecuteNonQuery();

            _logger.LogInformation("Database migrated: added {Table}.{Column}.", table, column);
        }
    }

    private void FixModelDimensionSeed()
    {
        // SFace produces 128-dim embeddings; an earlier seed said 512.
        lock (_sync)
        {
            using var cmd = _connection!.CreateCommand();
            cmd.CommandText =
                "UPDATE AI_Models SET Dimension = 128, AcceptThreshold = 0.50, ReviewThreshold = 0.40 " +
                "WHERE Name = 'SFace-2021dec' AND Dimension = 512;";
            cmd.ExecuteNonQuery();
        }
    }

    private void MigrateLegacyData()
    {
        // Check if old "Persons" table has legacy categories
        // In the legacy schema, persons were stored in a basic table. If there are persons that haven't been copied
        // to the normalized schema, we can copy them.
        lock (_sync)
        {
            try
            {
                // Verify if legacy SQLite "Persons" table exists and copy data
                // In our new schema, "Persons" has RegistrationNo which is required.
                // If there's an old table or schema mismatch we adjust.
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed executing legacy database migration pass.");
            }
        }
    }

    // --- Persons API ---

    public IEnumerable<Person> GetPersons()
    {
        var list = new List<Person>();
        if (_connection == null) return list;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT Id, RegistrationNo, Name, PersonType, CampusId, DepartmentId, Status, ValidFrom, ValidTo, CreatedUtc FROM Persons ORDER BY Name;";

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new Person
                {
                    Id = reader.GetInt32(0),
                    RegistrationNo = reader.GetString(1),
                    Name = reader.GetString(2),
                    PersonType = reader.GetString(3),
                    CampusId = reader.GetInt32(4),
                    DepartmentId = reader.GetInt32(5),
                    Status = reader.GetString(6),
                    ValidFrom = DateTime.Parse(reader.GetString(7)),
                    ValidTo = DateTime.Parse(reader.GetString(8)),
                    CreatedUtc = DateTime.Parse(reader.GetString(9))
                });
            }
        }
        return list;
    }

    public IEnumerable<Person> SearchPersons(
        string query,
        int limit,
        IReadOnlyCollection<int>? allowedPersonIds = null)
    {
        var list = new List<Person>();
        if (_connection == null) return list;

        string token = (query ?? string.Empty).Trim();
        if (token.Length == 0) return list;

        int safeLimit = Math.Clamp(limit, 1, 50);
        int[]? allowedIds = allowedPersonIds?
            .Distinct()
            .ToArray();

        if (allowedIds is { Length: 0 }) return list;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            var scopeParameters = new List<string>();

            if (allowedIds != null)
            {
                for (int index = 0; index < allowedIds.Length; index++)
                {
                    string parameterName = $"$scope{index}";
                    scopeParameters.Add(parameterName);
                    cmd.Parameters.AddWithValue(
                        parameterName,
                        allowedIds[index]);
                }
            }

            string scopeClause = scopeParameters.Count == 0
                ? string.Empty
                : $" AND Id IN ({string.Join(", ", scopeParameters)})";

            cmd.CommandText = $@"
SELECT
    Id,
    RegistrationNo,
    Name,
    PersonType,
    CampusId,
    DepartmentId,
    Status,
    ValidFrom,
    ValidTo,
    CreatedUtc
FROM Persons
WHERE (
    instr(lower(Name), lower($query)) > 0
    OR instr(lower(RegistrationNo), lower($query)) > 0
    OR instr(CAST(Id AS TEXT), $query) > 0
){scopeClause}
ORDER BY
    CASE
        WHEN lower(RegistrationNo) = lower($query) THEN 0
        WHEN lower(Name) = lower($query) THEN 1
        WHEN CAST(Id AS TEXT) = $query THEN 2
        WHEN substr(lower(RegistrationNo), 1, length($query)) = lower($query) THEN 3
        WHEN substr(lower(Name), 1, length($query)) = lower($query) THEN 4
        WHEN substr(CAST(Id AS TEXT), 1, length($query)) = $query THEN 5
        ELSE 6
    END,
    Name COLLATE NOCASE,
    RegistrationNo COLLATE NOCASE,
    Id
LIMIT $limit;";

            cmd.Parameters.AddWithValue("$query", token);
            cmd.Parameters.AddWithValue("$limit", safeLimit);

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new Person
                {
                    Id = reader.GetInt32(0),
                    RegistrationNo = reader.GetString(1),
                    Name = reader.GetString(2),
                    PersonType = reader.GetString(3),
                    CampusId = reader.GetInt32(4),
                    DepartmentId = reader.GetInt32(5),
                    Status = reader.GetString(6),
                    ValidFrom = DateTime.Parse(reader.GetString(7)),
                    ValidTo = DateTime.Parse(reader.GetString(8)),
                    CreatedUtc = DateTime.Parse(reader.GetString(9))
                });
            }
        }

        return list;
    }

    public int CountPersons(
        string query,
        IReadOnlyCollection<int>? allowedPersonIds = null)
    {
        if (_connection == null) return 0;

        string token = (query ?? string.Empty).Trim();
        if (token.Length == 0) return 0;

        int[]? allowedIds = allowedPersonIds?
            .Distinct()
            .ToArray();

        if (allowedIds is { Length: 0 }) return 0;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            var scopeParameters = new List<string>();

            if (allowedIds != null)
            {
                for (int index = 0; index < allowedIds.Length; index++)
                {
                    string parameterName = $"$scope{index}";
                    scopeParameters.Add(parameterName);
                    cmd.Parameters.AddWithValue(
                        parameterName,
                        allowedIds[index]);
                }
            }

            string scopeClause = scopeParameters.Count == 0
                ? string.Empty
                : $" AND Id IN ({string.Join(", ", scopeParameters)})";

            cmd.CommandText = $@"
SELECT COUNT(*)
FROM Persons
WHERE (
    instr(lower(Name), lower($query)) > 0
    OR instr(lower(RegistrationNo), lower($query)) > 0
    OR instr(CAST(Id AS TEXT), $query) > 0
){scopeClause};";

            cmd.Parameters.AddWithValue("$query", token);

            return Convert.ToInt32(cmd.ExecuteScalar());
        }
    }

    public PersonPageResult GetPersonsPage(PersonPageRequest request)
    {
        if (_connection == null) return PersonPageResult.Empty;

        lock (_sync)
        {
            return PersonPageStore.GetPage(_connection, request, postgres: false);
        }
    }

    public IReadOnlyList<PersonTypeTally> GetPersonTallies(
        string? search,
        DateTime nowUtc,
        IReadOnlyCollection<int>? allowedPersonIds = null)
    {
        if (_connection == null) return Array.Empty<PersonTypeTally>();

        lock (_sync)
        {
            return PersonPageStore.GetTallies(_connection, search, nowUtc, allowedPersonIds, postgres: false);
        }
    }

    public IReadOnlyList<AccessLog> GetRecentAccessLogsForPerson(
        int personId,
        string eventClassification,
        int limit)
    {
        if (_connection == null) return Array.Empty<AccessLog>();

        lock (_sync)
        {
            return PersonPageStore.GetRecentForPerson(_connection, personId, eventClassification, limit, postgres: false);
        }
    }

    public Person? GetPersonById(int id)
    {
        if (_connection == null) return null;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT Id, RegistrationNo, Name, PersonType, CampusId, DepartmentId, Status, ValidFrom, ValidTo, CreatedUtc FROM Persons WHERE Id = $id;";
            cmd.Parameters.AddWithValue("$id", id);

            using var reader = cmd.ExecuteReader();
            if (reader.Read())
            {
                return new Person
                {
                    Id = reader.GetInt32(0),
                    RegistrationNo = reader.GetString(1),
                    Name = reader.GetString(2),
                    PersonType = reader.GetString(3),
                    CampusId = reader.GetInt32(4),
                    DepartmentId = reader.GetInt32(5),
                    Status = reader.GetString(6),
                    ValidFrom = DateTime.Parse(reader.GetString(7)),
                    ValidTo = DateTime.Parse(reader.GetString(8)),
                    CreatedUtc = DateTime.Parse(reader.GetString(9))
                };
            }
        }
        return null;
    }

    public int SavePerson(Person person)
    {
        if (_connection == null) return -1;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            if (person.Id <= 0)
            {
                cmd.CommandText = @"
INSERT INTO Persons (RegistrationNo, Name, PersonType, CampusId, DepartmentId, Status, ValidFrom, ValidTo, CreatedUtc)
VALUES ($regNo, $name, $type, $campus, $dept, $status, $from, $to, $created);
SELECT last_insert_rowid();";
            }
            else
            {
                cmd.CommandText = @"
UPDATE Persons SET 
    RegistrationNo = $regNo, Name = $name, PersonType = $type, 
    CampusId = $campus, DepartmentId = $dept, Status = $status, 
    ValidFrom = $from, ValidTo = $to
WHERE Id = $id;
SELECT $id;";
                cmd.Parameters.AddWithValue("$id", person.Id);
            }

            cmd.Parameters.AddWithValue("$regNo", person.RegistrationNo);
            cmd.Parameters.AddWithValue("$name", person.Name);
            cmd.Parameters.AddWithValue("$type", person.PersonType);
            cmd.Parameters.AddWithValue("$campus", person.CampusId);
            cmd.Parameters.AddWithValue("$dept", person.DepartmentId);
            cmd.Parameters.AddWithValue("$status", person.Status);
            cmd.Parameters.AddWithValue("$from", person.ValidFrom.ToString("o"));
            cmd.Parameters.AddWithValue("$to", person.ValidTo.ToString("o"));
            cmd.Parameters.AddWithValue("$created", person.CreatedUtc.ToString("o"));

            return Convert.ToInt32(cmd.ExecuteScalar());
        }
    }

    public void DeletePerson(int id)
    {
        if (_connection == null) return;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "DELETE FROM Persons WHERE Id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
    }

    // --- REC-1 R2: template origins (SQL shared in FaceTemplateSourceStore) ---

    public int SaveFaceTemplateSource(FaceTemplateSource source)
    {
        if (_connection == null) return -1;

        lock (_sync)
        {
            return FaceTemplateSourceStore.Save(_connection, source, postgres: false);
        }
    }

    public IReadOnlyList<FaceTemplateSource> GetFaceTemplateSources(int personId, bool includeRemoved = false)
    {
        if (_connection == null) return Array.Empty<FaceTemplateSource>();

        lock (_sync)
        {
            return FaceTemplateSourceStore.GetForPerson(_connection, personId, includeRemoved);
        }
    }

    public FaceTemplateSource? GetFaceTemplateSourceById(int id)
    {
        if (_connection == null) return null;

        lock (_sync)
        {
            return FaceTemplateSourceStore.GetById(_connection, id);
        }
    }

    public bool MarkFaceTemplateSourceRemoved(int id, string removedBy, string reason, DateTime removedUtc)
    {
        if (_connection == null) return false;

        lock (_sync)
        {
            return FaceTemplateSourceStore.MarkRemoved(_connection, id, removedBy, reason, removedUtc, postgres: false);
        }
    }

    public bool SaveGalleryScanState(GalleryScanState state)
    {
        if (_connection == null) return false;

        lock (_sync)
        {
            return GalleryScanStateStore.Save(_connection, state, postgres: false);
        }
    }

    public GalleryScanState? GetGalleryScanState()
    {
        if (_connection == null) return null;

        lock (_sync)
        {
            return GalleryScanStateStore.Get(_connection);
        }
    }

    // --- Face Profiles & Embeddings API ---

    public IEnumerable<FaceProfile> GetFaceProfiles(int personId)
    {
        var list = new List<FaceProfile>();
        if (_connection == null) return list;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT Id, PersonId, EnrollQualityScore, IsDefault, CreatedUtc FROM FaceProfiles WHERE PersonId = $pid;";
            cmd.Parameters.AddWithValue("$pid", personId);

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new FaceProfile
                {
                    Id = reader.GetInt32(0),
                    PersonId = reader.GetInt32(1),
                    EnrollQualityScore = reader.GetDouble(2),
                    IsDefault = reader.GetInt32(3) != 0,
                    CreatedUtc = DateTime.Parse(reader.GetString(4))
                });
            }
        }
        return list;
    }

    public int SaveFaceProfile(FaceProfile profile)
    {
        if (_connection == null) return -1;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = @"
INSERT INTO FaceProfiles (PersonId, EnrollQualityScore, IsDefault, CreatedUtc)
VALUES ($pid, $qual, $def, $created);
SELECT last_insert_rowid();";
            cmd.Parameters.AddWithValue("$pid", profile.PersonId);
            cmd.Parameters.AddWithValue("$qual", profile.EnrollQualityScore);
            cmd.Parameters.AddWithValue("$def", profile.IsDefault ? 1 : 0);
            cmd.Parameters.AddWithValue("$created", profile.CreatedUtc.ToString("o"));

            return Convert.ToInt32(cmd.ExecuteScalar());
        }
    }

    public int SaveFaceEmbedding(FaceEmbedding embedding)
    {
        if (_connection == null) return -1;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = @"
INSERT INTO FaceEmbeddings (ProfileId, ModelId, SourceFile, FileSha256, Embedding, CreatedUtc)
VALUES ($profId, $modId, $file, $sha, $emb, $created);
SELECT last_insert_rowid();";
            cmd.Parameters.AddWithValue("$profId", embedding.ProfileId);
            cmd.Parameters.AddWithValue("$modId", embedding.ModelId);
            cmd.Parameters.AddWithValue("$file", embedding.SourceFile);
            cmd.Parameters.AddWithValue("$sha", embedding.FileSha256);
            cmd.Parameters.AddWithValue("$emb", ToBytes(embedding.Embedding));
            cmd.Parameters.AddWithValue("$created", embedding.CreatedUtc.ToString("o"));

            return Convert.ToInt32(cmd.ExecuteScalar());
        }
    }

    public IEnumerable<FaceEmbedding> LoadActiveEmbeddings()
    {
        var list = new List<FaceEmbedding>();
        if (_connection == null) return list;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT Id, ProfileId, ModelId, SourceFile, FileSha256, Embedding, CreatedUtc FROM FaceEmbeddings;";

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new FaceEmbedding
                {
                    Id = reader.GetInt32(0),
                    ProfileId = reader.GetInt32(1),
                    ModelId = reader.GetInt32(2),
                    SourceFile = reader.GetString(3),
                    FileSha256 = reader.GetString(4),
                    Embedding = ToFloats((byte[])reader[5]),
                    CreatedUtc = DateTime.Parse(reader.GetString(6))
                });
            }
        }
        return list;
    }

    public int CountActiveEmbeddings()
    {
        if (_connection == null) return 0;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM FaceEmbeddings;";
            return Convert.ToInt32(cmd.ExecuteScalar() ?? 0);
        }
    }

    public void DeleteFaceEmbedding(int id)
    {
        if (_connection == null) return;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "DELETE FROM FaceEmbeddings WHERE Id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
    }

    // --- Access Logs API ---

    public void CorrelateAccessEvent(int accessLogId, int? relatedEventId, string? verificationLevel, string? decision)
    {
        if (_connection == null) return;

        var sets = new List<string>();
        if (relatedEventId.HasValue) sets.Add("RelatedEventId = $rel");
        if (!string.IsNullOrWhiteSpace(verificationLevel)) sets.Add("VerificationLevel = $ver");
        if (!string.IsNullOrWhiteSpace(decision)) sets.Add("Decision = $dec");
        if (sets.Count == 0) return;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = $"UPDATE AccessLogs SET {string.Join(", ", sets)} WHERE Id = $id;";
            cmd.Parameters.AddWithValue("$id", accessLogId);
            if (relatedEventId.HasValue) cmd.Parameters.AddWithValue("$rel", relatedEventId.Value);
            if (!string.IsNullOrWhiteSpace(verificationLevel)) cmd.Parameters.AddWithValue("$ver", verificationLevel);
            if (!string.IsNullOrWhiteSpace(decision)) cmd.Parameters.AddWithValue("$dec", decision);
            cmd.ExecuteNonQuery();
        }
    }

    public IEnumerable<AccessLog> GetRecentAccessLogs(int limit, bool includeSimulated = false)
    {
        var list = new List<AccessLog>();
        if (_connection == null) return list;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            // P7b: simulated/test rows excluded unless explicitly requested.
            string simulatedFilter = includeSimulated ? "" : " WHERE IsSimulated = 0";
            cmd.CommandText = $@"
SELECT Id, TimestampUtc, PersonId, UnknownPersonId, CameraId, Similarity, IsMatch, Direction, LivenessVerified, LivenessScore, Decision, Category, ClipFile, EventClassification, VerificationLevel, RelatedEventId, IsSimulated, SnapshotFile, EvidenceExpiredUtc
FROM AccessLogs{simulatedFilter} ORDER BY Id DESC LIMIT $limit;";
            cmd.Parameters.AddWithValue("$limit", limit);

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new AccessLog
                {
                    Id = reader.GetInt32(0),
                    TimestampUtc = ParseUtcTimestamp(reader.GetString(1)),
                    PersonId = reader.IsDBNull(2) ? null : reader.GetInt32(2),
                    UnknownPersonId = reader.IsDBNull(3) ? null : reader.GetInt32(3),
                    CameraId = reader.GetString(4),
                    Similarity = reader.GetDouble(5),
                    IsMatch = reader.GetInt32(6) != 0,
                    Direction = reader.GetString(7),
                    LivenessVerified = reader.GetInt32(8) != 0,
                    LivenessScore = reader.IsDBNull(9) ? null : reader.GetDouble(9),
                    Decision = reader.GetString(10),
                    Category = reader.GetString(11),
                    ClipFile = reader.IsDBNull(12) ? null : reader.GetString(12),
                    EventClassification = reader.GetString(13),
                    VerificationLevel = reader.GetString(14),
                    RelatedEventId = reader.IsDBNull(15) ? null : reader.GetInt32(15),
                    IsSimulated = reader.GetInt32(16) != 0,
                    SnapshotFile = reader.IsDBNull(17) ? null : reader.GetString(17), EvidenceExpiredUtc = ReadOptionalUtc(reader, 18)
                });
            }
        }
        return list;
    }

    public AccessLog? GetAccessLogById(int id)
    {
        if (_connection == null || id <= 0) return null;
        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = @"
SELECT Id, TimestampUtc, PersonId, UnknownPersonId, CameraId, Similarity, IsMatch, Direction, LivenessVerified, LivenessScore, Decision, Category, ClipFile, EventClassification, VerificationLevel, RelatedEventId, IsSimulated, SnapshotFile, EvidenceExpiredUtc
FROM AccessLogs WHERE Id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            using var reader = cmd.ExecuteReader();
            return reader.Read() ? ReadAccessLog(reader) : null;
        }
    }

    public IEnumerable<AccessLog> GetAccessLogsInRange(DateTime fromUtc, DateTime toUtc, bool includeSimulated = false)
    {
        var list = new List<AccessLog>();
        if (_connection == null) return list;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            // P7b: simulated/test rows excluded unless explicitly requested.
            string simulatedFilter = includeSimulated ? "" : " AND IsSimulated = 0";
            cmd.CommandText = $@"
SELECT Id, TimestampUtc, PersonId, UnknownPersonId, CameraId, Similarity, IsMatch, Direction, LivenessVerified, LivenessScore, Decision, Category, ClipFile, EventClassification, VerificationLevel, RelatedEventId, IsSimulated, SnapshotFile, EvidenceExpiredUtc
FROM AccessLogs WHERE TimestampUtc >= $from AND TimestampUtc < $to{simulatedFilter} ORDER BY Id DESC;";
            cmd.Parameters.AddWithValue("$from", fromUtc.ToString("o"));
            cmd.Parameters.AddWithValue("$to", toUtc.ToString("o"));

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new AccessLog
                {
                    Id = reader.GetInt32(0),
                    TimestampUtc = ParseUtcTimestamp(reader.GetString(1)),
                    PersonId = reader.IsDBNull(2) ? null : reader.GetInt32(2),
                    UnknownPersonId = reader.IsDBNull(3) ? null : reader.GetInt32(3),
                    CameraId = reader.GetString(4),
                    Similarity = reader.GetDouble(5),
                    IsMatch = reader.GetInt32(6) != 0,
                    Direction = reader.GetString(7),
                    LivenessVerified = reader.GetInt32(8) != 0,
                    LivenessScore = reader.IsDBNull(9) ? null : reader.GetDouble(9),
                    Decision = reader.GetString(10),
                    Category = reader.GetString(11),
                    ClipFile = reader.IsDBNull(12) ? null : reader.GetString(12),
                    EventClassification = reader.GetString(13),
                    VerificationLevel = reader.GetString(14),
                    RelatedEventId = reader.IsDBNull(15) ? null : reader.GetInt32(15),
                    IsSimulated = reader.GetInt32(16) != 0,
                    SnapshotFile = reader.IsDBNull(17) ? null : reader.GetString(17), EvidenceExpiredUtc = ReadOptionalUtc(reader, 18)
                });
            }
        }
        return list;
    }


    private static DateTime ParseUtcTimestamp(string value)
    {
        var parsed = DateTime.Parse(
            value,
            System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.RoundtripKind);

        return parsed.Kind == DateTimeKind.Utc ? parsed : parsed.ToUniversalTime();
    }

    private static DateTime? ReadOptionalUtc(Microsoft.Data.Sqlite.SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : ParseUtcTimestamp(reader.GetString(ordinal));

    private static AccessLog ReadAccessLog(Microsoft.Data.Sqlite.SqliteDataReader reader) => new()
    {
        Id = reader.GetInt32(0),
        TimestampUtc = ParseUtcTimestamp(reader.GetString(1)),
        PersonId = reader.IsDBNull(2) ? null : reader.GetInt32(2),
        UnknownPersonId = reader.IsDBNull(3) ? null : reader.GetInt32(3),
        CameraId = reader.GetString(4),
        Similarity = reader.GetDouble(5),
        IsMatch = reader.GetInt32(6) != 0,
        Direction = reader.GetString(7),
        LivenessVerified = reader.GetInt32(8) != 0,
        LivenessScore = reader.IsDBNull(9) ? null : reader.GetDouble(9),
        Decision = reader.GetString(10),
        Category = reader.GetString(11),
        ClipFile = reader.IsDBNull(12) ? null : reader.GetString(12),
        EventClassification = reader.GetString(13),
        VerificationLevel = reader.GetString(14),
        RelatedEventId = reader.IsDBNull(15) ? null : reader.GetInt32(15),
        IsSimulated = reader.GetInt32(16) != 0,
        SnapshotFile = reader.IsDBNull(17) ? null : reader.GetString(17), EvidenceExpiredUtc = ReadOptionalUtc(reader, 18)
    };

    public RecognitionObservationSaveResult SaveRecognitionObservation(Guid eventId, AccessLog log, ObservationAlertIntent? intent, bool accessEligible)
    {
        if (_connection == null) throw new InvalidOperationException("Observation storage is unavailable.");
        lock (_sync)
        {
            using var tx = _connection.BeginTransaction(deferred: false);
            var saved = RecognitionObservationStore.Save(_connection, tx, eventId, log, intent, accessEligible, postgres: false);
            tx.Commit(); return saved;
        }
    }

    public AccessLog? GetRecognitionObservation(Guid eventId)
    {
        if (_connection == null) throw new InvalidOperationException("Observation storage is unavailable.");
        lock (_sync)
        {
            var id = RecognitionObservationStore.Find(_connection, eventId, postgres: false);
            return id.HasValue ? GetAccessLogById(id.Value) : null;
        }
    }

    public bool IsRecognitionObservationHistorical(int accessLogId)
    {
        if (_connection == null) throw new InvalidOperationException("Observation storage is unavailable.");
        lock (_sync)
        {
            return RecognitionObservationStore.IsHistorical(_connection, accessLogId);
        }
    }

    public IReadOnlyDictionary<int, bool> GetRecognitionObservationRevocations(IReadOnlyCollection<int> accessLogIds)
    {
        if (_connection == null) throw new InvalidOperationException("Observation storage is unavailable.");
        lock (_sync)
        {
            return RecognitionObservationStore.GetRevocations(_connection, accessLogIds);
        }
    }

    public void RevokeRecognitionObservationAuthority(Guid eventId)
    {
        if (_connection == null) throw new InvalidOperationException("Observation storage is unavailable.");
        lock (_sync)
        {
            RecognitionObservationStore.Revoke(_connection, eventId, postgres: false);
        }
    }

    public ObservationAlertWorkTicket SaveAccessLogWithAlertIntent(AccessLog log, ObservationAlertIntent intent)
    {
        intent.Validate(log);
        if (_connection == null) throw new InvalidOperationException("Observation admission storage is unavailable.");
        lock (_sync)
        {
            using var tx = _connection.BeginTransaction(deferred: false);
            using var cmd = _connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"
INSERT INTO AccessLogs (TimestampUtc, PersonId, UnknownPersonId, CameraId, Similarity, IsMatch, Direction, LivenessVerified, LivenessScore, Decision, Category, ClipFile, EventClassification, VerificationLevel, RelatedEventId, IsSimulated, SnapshotFile)
VALUES ($ts, $pid, $uid, $cam, $simil, $match, $dir, $live, $score, $dec, $cat, $clip, $cls, $ver, $rel, $sim, $snap);
SELECT last_insert_rowid();";
            AddAccessLogParameters(cmd, log);
            int accessId = Convert.ToInt32(cmd.ExecuteScalar());
            var id = ObservationAlertRecoveryStore.Enqueue(_connection, tx, intent with { AccessLogId = accessId }, postgres: false);
            tx.Commit();
            return new(accessId, id);
        }
    }

    public IReadOnlyList<Guid> GetDueObservationAlertWork(DateTime nowUtc, int limit = 25)
    {
        if (_connection == null) throw new InvalidOperationException("Observation admission storage is unavailable.");
        lock (_sync)
        {
            return ObservationAlertRecoveryStore.GetDue(_connection, nowUtc, limit, postgres: false);
        }
    }

    public ObservationAlertWorkResult TryProcessObservationAlertWork(Guid id, TimeProvider clock, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (_connection == null) throw new InvalidOperationException("Observation admission storage is unavailable.");
        lock (_sync)
        {
            using var tx = _connection.BeginTransaction(deferred: false);
            var result = ObservationAlertRecoveryStore.TryProcess(_connection, tx, id, clock, token, postgres: false);
            token.ThrowIfCancellationRequested();
            tx.Commit();
            return result;
        }
    }

    public IReadOnlyList<ObservationAlertWork> GetObservationAlertWork(int limit = 100)
    {
        if (_connection == null) throw new InvalidOperationException("Observation admission storage is unavailable.");
        lock (_sync)
        {
            return ObservationAlertRecoveryStore.Inspect(_connection, limit);
        }
    }

    public int SaveAccessLog(AccessLog log)
    {
        if (_connection == null) return -1;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = @"
INSERT INTO AccessLogs (TimestampUtc, PersonId, UnknownPersonId, CameraId, Similarity, IsMatch, Direction, LivenessVerified, LivenessScore, Decision, Category, ClipFile, EventClassification, VerificationLevel, RelatedEventId, IsSimulated, SnapshotFile)
VALUES ($ts, $pid, $uid, $cam, $simil, $match, $dir, $live, $score, $dec, $cat, $clip, $cls, $ver, $rel, $sim, $snap);
SELECT last_insert_rowid();";
            cmd.Parameters.AddWithValue("$ts", log.TimestampUtc.ToString("o"));
            cmd.Parameters.AddWithValue("$pid", (object?)log.PersonId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$uid", (object?)log.UnknownPersonId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$cam", log.CameraId);
            cmd.Parameters.AddWithValue("$simil", log.Similarity);
            cmd.Parameters.AddWithValue("$match", log.IsMatch ? 1 : 0);
            cmd.Parameters.AddWithValue("$dir", log.Direction);
            cmd.Parameters.AddWithValue("$live", log.LivenessVerified ? 1 : 0);
            cmd.Parameters.AddWithValue("$score", (object?)log.LivenessScore ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$dec", log.Decision);
            cmd.Parameters.AddWithValue("$cat", log.Category);
            cmd.Parameters.AddWithValue("$clip", (object?)log.ClipFile ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$cls", log.EventClassification);
            cmd.Parameters.AddWithValue("$ver", log.VerificationLevel);
            cmd.Parameters.AddWithValue("$rel", (object?)log.RelatedEventId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$sim", log.IsSimulated ? 1 : 0);
            cmd.Parameters.AddWithValue("$snap", (object?)log.SnapshotFile ?? DBNull.Value);

            return Convert.ToInt32(cmd.ExecuteScalar());
        }
    }


    public AccessLogSaveResult SaveAccessLogWithCorrelation(
        AccessLog log, AccessCorrelation correlation)
    {
        if (_connection == null) return new(-1, false);
        if (string.IsNullOrWhiteSpace(correlation.ReplayKey))
            throw new ArgumentException("Correlation ReplayKey is required.", nameof(correlation));

        lock (_sync)
        {
            using var tx = _connection.BeginTransaction(deferred: false);

            using (var recent = _connection.CreateCommand())
            {
                recent.Transaction = tx;
                recent.CommandText = @"
SELECT c.AccessLogId
FROM AccessCorrelations c
JOIN AccessLogs a ON a.Id = c.AccessLogId
WHERE c.CredentialReference = $credential
  AND c.AccessPointId = $point
  AND a.Direction = $direction
  AND a.IsSimulated = $simulated
  AND c.StartedUtc >= $since
ORDER BY c.StartedUtc DESC LIMIT 1;";
                recent.Parameters.AddWithValue("$credential", correlation.CredentialReference ?? "");
                recent.Parameters.AddWithValue("$point", correlation.AccessPointId);
                recent.Parameters.AddWithValue("$direction", log.Direction);
                recent.Parameters.AddWithValue("$simulated", log.IsSimulated ? 1 : 0);
                recent.Parameters.AddWithValue("$since", log.TimestampUtc.AddSeconds(-3).ToString("o"));
                object? value = string.IsNullOrWhiteSpace(correlation.CredentialReference)
                    ? null
                    : recent.ExecuteScalar();
                if (value != null && value != DBNull.Value)
                {
                    tx.Commit();
                    return new(Convert.ToInt32(value), false);
                }
            }

            using (var existing = _connection.CreateCommand())
            {
                existing.Transaction = tx;
                existing.CommandText = "SELECT AccessLogId FROM AccessCorrelations WHERE ReplayKey = $key LIMIT 1;";
                existing.Parameters.AddWithValue("$key", correlation.ReplayKey);
                object? value = existing.ExecuteScalar();
                if (value != null && value != DBNull.Value)
                {
                    tx.Commit();
                    return new(Convert.ToInt32(value), false);
                }
            }

            int accessId;
            using (var cmd = _connection.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = @"
INSERT INTO AccessLogs (TimestampUtc, PersonId, UnknownPersonId, CameraId, Similarity, IsMatch, Direction, LivenessVerified, LivenessScore, Decision, Category, ClipFile, EventClassification, VerificationLevel, RelatedEventId, IsSimulated, SnapshotFile)
VALUES ($ts, $pid, $uid, $cam, $simil, $match, $dir, $live, $score, $dec, $cat, $clip, $cls, $ver, $rel, $sim, $snap);
SELECT last_insert_rowid();";
                AddAccessLogParameters(cmd, log);
                accessId = Convert.ToInt32(cmd.ExecuteScalar());
            }

            using (var cmd = _connection.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = @"
INSERT INTO AccessCorrelations
(AccessLogId, ReplayKey, CredentialReference, CredentialPersonId, VisitorId, AccessPointId,
 FaceVerificationRequired, State, StartedUtc, ExpiresUtc, CompletedUtc,
 FaceObservationId, FacePersonId, FaceCameraId, Reason, Version,
 DoorControllerId, DoorCommandState, DoorCommandToken,
 DoorCommandClaimedUtc, DoorCommandCompletedUtc, DoorCommandError)
VALUES
($access, $key, $credential, $person, $visitor, $point,
 $required, $state, $started, $expires, $completed,
 $observation, $facePerson, $faceCamera, $reason, $version,
 $controller, $doorState, $doorToken,
 $claimed, $doorCompleted, $doorError);";
                AddCorrelationParameters(cmd, accessId, correlation);
                cmd.ExecuteNonQuery();
            }

            tx.Commit();
            return new(accessId, true);
        }
    }

    public AccessCorrelation? GetAccessCorrelation(int accessLogId)
    {
        if (_connection == null || accessLogId <= 0) return null;
        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = @"
SELECT AccessLogId, ReplayKey, CredentialReference, CredentialPersonId, VisitorId,
       AccessPointId, FaceVerificationRequired, State, StartedUtc, ExpiresUtc,
       CompletedUtc, FaceObservationId, FacePersonId, FaceCameraId, Reason,
       Version, DoorControllerId, DoorCommandState, DoorCommandToken,
       DoorCommandClaimedUtc, DoorCommandCompletedUtc, DoorCommandError
FROM AccessCorrelations WHERE AccessLogId = $id;";
            cmd.Parameters.AddWithValue("$id", accessLogId);
            using var reader = cmd.ExecuteReader();
            return reader.Read() ? ReadCorrelation(reader) : null;
        }
    }

    public AccessCorrelation? GetAccessCorrelationByReplayKey(string replayKey)
    {
        if (_connection == null || string.IsNullOrWhiteSpace(replayKey)) return null;
        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = @"
SELECT AccessLogId, ReplayKey, CredentialReference, CredentialPersonId, VisitorId,
       AccessPointId, FaceVerificationRequired, State, StartedUtc, ExpiresUtc,
       CompletedUtc, FaceObservationId, FacePersonId, FaceCameraId, Reason,
       Version, DoorControllerId, DoorCommandState, DoorCommandToken,
       DoorCommandClaimedUtc, DoorCommandCompletedUtc, DoorCommandError
FROM AccessCorrelations WHERE ReplayKey = $key LIMIT 1;";
            cmd.Parameters.AddWithValue("$key", replayKey);
            using var reader = cmd.ExecuteReader();
            return reader.Read() ? ReadCorrelation(reader) : null;
        }
    }

    public bool TryFinalizeAccessCorrelation(
        int accessLogId, int observationId, int facePersonId, string faceCameraId,
        bool identitiesMatch, int expectedVersion, DateTime completedUtc, string reason)
    {
        if (_connection == null) return false;
        lock (_sync)
        {
            using var tx = _connection.BeginTransaction();
            string identityPredicate = identitiesMatch
                ? "CredentialPersonId = $facePerson"
                : "CredentialPersonId IS NOT NULL AND CredentialPersonId <> $facePerson";
            string state = identitiesMatch ? "Granted" : "Denied";
            string decision = identitiesMatch ? "Grant" : "Reject";
            string verification = identitiesMatch ? "Correlated" : "Unverified";

            using var correlation = _connection.CreateCommand();
            correlation.Transaction = tx;
            correlation.CommandText = $@"
UPDATE AccessCorrelations
SET State = $state,
    CompletedUtc = $completed,
    FaceObservationId = $observation,
    FacePersonId = $facePerson,
    FaceCameraId = $faceCamera,
    Reason = $reason,
    Version = Version + 1,
    DoorCommandState = CASE WHEN $matched = 1 THEN DoorCommandState ELSE 'Skipped' END,
    DoorCommandError = CASE WHEN $matched = 1 THEN DoorCommandError ELSE $reason END
WHERE AccessLogId = $id
  AND State = 'AwaitingFace'
  AND Version = $version
  AND (ExpiresUtc IS NULL OR ExpiresUtc > $completed)
  AND {identityPredicate}
  AND NOT EXISTS (
      SELECT 1 FROM AccessCorrelations used
      WHERE used.FaceObservationId = $observation
  )
  AND EXISTS (
      SELECT 1
      FROM AccessLogs obs
      JOIN AccessLogs acc ON acc.Id = AccessCorrelations.AccessLogId
      JOIN Persons credentialPerson ON credentialPerson.Id = acc.PersonId
      JOIN Cameras cam ON cam.Name = $faceCamera COLLATE NOCASE
      WHERE obs.Id = $observation
        AND obs.EventClassification = 'Observation'
        AND NOT EXISTS (SELECT 1 FROM RecognitionObservations r WHERE r.AccessLogId=obs.Id AND r.AccessEligible=0)
        AND obs.IsMatch = 1
        AND obs.PersonId = $facePerson
        AND obs.CameraId = $faceCamera COLLATE NOCASE
        AND obs.RelatedEventId IS NULL
        AND obs.IsSimulated = acc.IsSimulated
        AND credentialPerson.Status = 'Active' COLLATE NOCASE
        AND obs.Direction COLLATE NOCASE = acc.Direction COLLATE NOCASE
        AND cam.Enabled = 1
        AND cam.AssociatedAccessPointId COLLATE NOCASE = AccessCorrelations.AccessPointId COLLATE NOCASE
        AND (cam.OperationalPurpose = 'AccessVerification' COLLATE NOCASE
             OR cam.OperationalPurpose = 'FaceAccess' COLLATE NOCASE)
  );";
            correlation.Parameters.AddWithValue("$state", state);
            correlation.Parameters.AddWithValue("$completed", completedUtc.ToString("o"));
            correlation.Parameters.AddWithValue("$observation", observationId);
            correlation.Parameters.AddWithValue("$facePerson", facePersonId);
            correlation.Parameters.AddWithValue("$faceCamera", faceCameraId ?? "");
            correlation.Parameters.AddWithValue("$reason", reason ?? "");
            correlation.Parameters.AddWithValue("$matched", identitiesMatch ? 1 : 0);
            correlation.Parameters.AddWithValue("$id", accessLogId);
            correlation.Parameters.AddWithValue("$version", expectedVersion);

            if (correlation.ExecuteNonQuery() != 1)
            {
                tx.Rollback();
                return false;
            }

            using var access = _connection.CreateCommand();
            access.Transaction = tx;
            access.CommandText = @"
UPDATE AccessLogs
SET RelatedEventId = $observation,
    Decision = $decision,
    VerificationLevel = $verification
WHERE Id = $id AND EventClassification = 'Access';";
            access.Parameters.AddWithValue("$observation", observationId);
            access.Parameters.AddWithValue("$decision", decision);
            access.Parameters.AddWithValue("$verification", verification);
            access.Parameters.AddWithValue("$id", accessLogId);
            if (access.ExecuteNonQuery() != 1)
            {
                tx.Rollback();
                return false;
            }

            using var observation = _connection.CreateCommand();
            observation.Transaction = tx;
            observation.CommandText = @"
UPDATE AccessLogs
SET RelatedEventId = $id
WHERE Id = $observation
  AND EventClassification = 'Observation'
  AND RelatedEventId IS NULL;";
            observation.Parameters.AddWithValue("$id", accessLogId);
            observation.Parameters.AddWithValue("$observation", observationId);
            if (observation.ExecuteNonQuery() != 1)
            {
                tx.Rollback();
                return false;
            }

            tx.Commit();
            return true;
        }
    }

    public int ExpirePendingAccessCorrelations(DateTime nowUtc)
    {
        if (_connection == null) return 0;
        lock (_sync)
        {
            using var tx = _connection.BeginTransaction();
            using var access = _connection.CreateCommand();
            access.Transaction = tx;
            access.CommandText = @"
UPDATE AccessLogs
SET Decision = 'Reject', VerificationLevel = 'Unverified'
WHERE Id IN (
    SELECT AccessLogId FROM AccessCorrelations
    WHERE State = 'AwaitingFace' AND ExpiresUtc IS NOT NULL AND ExpiresUtc <= $now
);";
            access.Parameters.AddWithValue("$now", nowUtc.ToString("o"));
            access.ExecuteNonQuery();

            using var correlation = _connection.CreateCommand();
            correlation.Transaction = tx;
            correlation.CommandText = @"
UPDATE AccessCorrelations
SET State = 'Expired',
    CompletedUtc = $now,
    Reason = 'Face verification timed out.',
    Version = Version + 1,
    DoorCommandState = 'Skipped',
    DoorCommandError = 'Face verification timed out.'
WHERE State = 'AwaitingFace' AND ExpiresUtc IS NOT NULL AND ExpiresUtc <= $now;";
            correlation.Parameters.AddWithValue("$now", nowUtc.ToString("o"));
            int count = correlation.ExecuteNonQuery();
            tx.Commit();
            return count;
        }
    }

    public bool TryClaimDoorCommand(
        int accessLogId, int expectedVersion, string controllerId,
        string commandToken, DateTime claimedUtc)
    {
        if (_connection == null) return false;
        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = @"
UPDATE AccessCorrelations
SET DoorControllerId = $controller,
    DoorCommandState = 'Claimed',
    DoorCommandToken = $token,
    DoorCommandClaimedUtc = $claimed
WHERE AccessLogId = $id
  AND Version = $version
  AND State IN ('NotRequired', 'Granted')
  AND DoorCommandState = 'NotRequested'
  AND EXISTS (
      SELECT 1 FROM AccessLogs a
      WHERE a.Id = AccessCorrelations.AccessLogId
        AND a.EventClassification = 'Access'
        AND a.Decision = 'Grant'
        AND a.VerificationLevel IN ('Verified', 'Correlated')
        AND a.IsSimulated = 0
        AND (
            (a.PersonId IS NOT NULL AND EXISTS (
                SELECT 1 FROM Persons p
                WHERE p.Id = a.PersonId
                  AND p.Status = 'Active' COLLATE NOCASE
            ))
            OR
            (a.PersonId IS NULL AND AccessCorrelations.VisitorId IS NOT NULL AND EXISTS (
                SELECT 1 FROM Visitors v
                WHERE v.Id = AccessCorrelations.VisitorId
                  AND LOWER(v.Gate) = LOWER(a.CameraId)
                  AND (
                    (LOWER(a.Direction) = 'entry' AND v.Status = 'Checked In' COLLATE NOCASE
                     AND v.PassStatus = 'Active' COLLATE NOCASE
                     AND v.ValidUntilUtc IS NOT NULL AND v.ValidUntilUtc >= $claimed)
                    OR
                    (LOWER(a.Direction) = 'exit' AND v.Status = 'Checked Out' COLLATE NOCASE)
                  )
            ))
        )
  );";
            cmd.Parameters.AddWithValue("$controller", controllerId);
            cmd.Parameters.AddWithValue("$token", commandToken);
            cmd.Parameters.AddWithValue("$claimed", claimedUtc.ToString("o"));
            cmd.Parameters.AddWithValue("$id", accessLogId);
            cmd.Parameters.AddWithValue("$version", expectedVersion);
            return cmd.ExecuteNonQuery() == 1;
        }
    }

    public bool CompleteDoorCommand(
        int accessLogId, string commandToken, bool succeeded,
        string? error, DateTime completedUtc)
    {
        if (_connection == null) return false;
        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = @"
UPDATE AccessCorrelations
SET DoorCommandState = $state,
    DoorCommandCompletedUtc = $completed,
    DoorCommandError = $error
WHERE AccessLogId = $id
  AND DoorCommandState = 'Claimed'
  AND DoorCommandToken = $token;";
            cmd.Parameters.AddWithValue("$state", succeeded ? "Succeeded" : "Failed");
            cmd.Parameters.AddWithValue("$completed", completedUtc.ToString("o"));
            cmd.Parameters.AddWithValue("$error", error ?? "");
            cmd.Parameters.AddWithValue("$id", accessLogId);
            cmd.Parameters.AddWithValue("$token", commandToken);
            return cmd.ExecuteNonQuery() == 1;
        }
    }

    public bool MarkDoorCommandSkipped(
        int accessLogId, int expectedVersion, string reason, DateTime completedUtc)
    {
        if (_connection == null) return false;
        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = @"
UPDATE AccessCorrelations
SET DoorCommandState = 'Skipped',
    DoorCommandCompletedUtc = $completed,
    DoorCommandError = $reason
WHERE AccessLogId = $id
  AND Version = $version
  AND DoorCommandState = 'NotRequested';";
            cmd.Parameters.AddWithValue("$completed", completedUtc.ToString("o"));
            cmd.Parameters.AddWithValue("$reason", reason ?? "");
            cmd.Parameters.AddWithValue("$id", accessLogId);
            cmd.Parameters.AddWithValue("$version", expectedVersion);
            return cmd.ExecuteNonQuery() == 1;
        }
    }

    private static void AddAccessLogParameters(SqliteCommand cmd, AccessLog log)
    {
        cmd.Parameters.AddWithValue("$ts", log.TimestampUtc.ToString("o"));
        cmd.Parameters.AddWithValue("$pid", (object?)log.PersonId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$uid", (object?)log.UnknownPersonId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$cam", log.CameraId);
        cmd.Parameters.AddWithValue("$simil", log.Similarity);
        cmd.Parameters.AddWithValue("$match", log.IsMatch ? 1 : 0);
        cmd.Parameters.AddWithValue("$dir", log.Direction);
        cmd.Parameters.AddWithValue("$live", log.LivenessVerified ? 1 : 0);
        cmd.Parameters.AddWithValue("$score", (object?)log.LivenessScore ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$dec", log.Decision);
        cmd.Parameters.AddWithValue("$cat", log.Category);
        cmd.Parameters.AddWithValue("$clip", (object?)log.ClipFile ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$cls", log.EventClassification);
        cmd.Parameters.AddWithValue("$ver", log.VerificationLevel);
        cmd.Parameters.AddWithValue("$rel", (object?)log.RelatedEventId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$sim", log.IsSimulated ? 1 : 0);
        cmd.Parameters.AddWithValue("$snap", (object?)log.SnapshotFile ?? DBNull.Value);
    }

    private static void AddCorrelationParameters(
        SqliteCommand cmd, int accessId, AccessCorrelation c)
    {
        cmd.Parameters.AddWithValue("$access", accessId);
        cmd.Parameters.AddWithValue("$key", c.ReplayKey);
        cmd.Parameters.AddWithValue("$credential", c.CredentialReference ?? "");
        cmd.Parameters.AddWithValue("$person", (object?)c.CredentialPersonId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$visitor", (object?)c.VisitorId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$point", c.AccessPointId);
        cmd.Parameters.AddWithValue("$required", c.FaceVerificationRequired ? 1 : 0);
        cmd.Parameters.AddWithValue("$state", c.State);
        cmd.Parameters.AddWithValue("$started", c.StartedUtc.ToString("o"));
        cmd.Parameters.AddWithValue("$expires", c.ExpiresUtc.HasValue ? c.ExpiresUtc.Value.ToString("o") : DBNull.Value);
        cmd.Parameters.AddWithValue("$completed", c.CompletedUtc.HasValue ? c.CompletedUtc.Value.ToString("o") : DBNull.Value);
        cmd.Parameters.AddWithValue("$observation", (object?)c.FaceObservationId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$facePerson", (object?)c.FacePersonId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$faceCamera", c.FaceCameraId ?? "");
        cmd.Parameters.AddWithValue("$reason", c.Reason ?? "");
        cmd.Parameters.AddWithValue("$version", c.Version);
        cmd.Parameters.AddWithValue("$controller", c.DoorControllerId ?? "");
        cmd.Parameters.AddWithValue("$doorState", c.DoorCommandState ?? "NotRequested");
        cmd.Parameters.AddWithValue("$doorToken", c.DoorCommandToken ?? "");
        cmd.Parameters.AddWithValue("$claimed", c.DoorCommandClaimedUtc.HasValue ? c.DoorCommandClaimedUtc.Value.ToString("o") : DBNull.Value);
        cmd.Parameters.AddWithValue("$doorCompleted", c.DoorCommandCompletedUtc.HasValue ? c.DoorCommandCompletedUtc.Value.ToString("o") : DBNull.Value);
        cmd.Parameters.AddWithValue("$doorError", c.DoorCommandError ?? "");
    }

    private static AccessCorrelation ReadCorrelation(SqliteDataReader r) => new()
    {
        AccessLogId = r.GetInt32(0),
        ReplayKey = r.GetString(1),
        CredentialReference = r.GetString(2),
        CredentialPersonId = r.IsDBNull(3) ? null : r.GetInt32(3),
        VisitorId = r.IsDBNull(4) ? null : r.GetInt32(4),
        AccessPointId = r.GetString(5),
        FaceVerificationRequired = r.GetInt32(6) != 0,
        State = r.GetString(7),
        StartedUtc = ParseUtcTimestamp(r.GetString(8)),
        ExpiresUtc = r.IsDBNull(9) ? null : ParseUtcTimestamp(r.GetString(9)),
        CompletedUtc = r.IsDBNull(10) ? null : ParseUtcTimestamp(r.GetString(10)),
        FaceObservationId = r.IsDBNull(11) ? null : r.GetInt32(11),
        FacePersonId = r.IsDBNull(12) ? null : r.GetInt32(12),
        FaceCameraId = r.GetString(13),
        Reason = r.GetString(14),
        Version = r.GetInt32(15),
        DoorControllerId = r.GetString(16),
        DoorCommandState = r.GetString(17),
        DoorCommandToken = r.GetString(18),
        DoorCommandClaimedUtc = r.IsDBNull(19) ? null : ParseUtcTimestamp(r.GetString(19)),
        DoorCommandCompletedUtc = r.IsDBNull(20) ? null : ParseUtcTimestamp(r.GetString(20)),
        DoorCommandError = r.GetString(21)
    };

    // --- Plate Events (ANPR) API ---

    public IEnumerable<PlateEvent> GetPlateEventsInRange(DateTime fromUtc, DateTime toUtc)
    {
        var list = new List<PlateEvent>();
        if (_connection == null) return list;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = @"
SELECT Id, TimestampUtc, PlateText, CameraId, Score, Category, Decision, Direction, ClipFile, ObservationSource, CropFile, CropStatus, EvidenceExpiredUtc
FROM PlateEvents WHERE TimestampUtc >= $from AND TimestampUtc < $to ORDER BY Id DESC;";
            cmd.Parameters.AddWithValue("$from", fromUtc.ToString("o"));
            cmd.Parameters.AddWithValue("$to", toUtc.ToString("o"));

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new PlateEvent
                {
                    Id = reader.GetInt32(0),
                    TimestampUtc = DateTime.Parse(reader.GetString(1)),
                    PlateText = reader.GetString(2),
                    CameraId = reader.GetString(3),
                    Score = reader.GetDouble(4),
                    Category = reader.GetString(5),
                    Decision = reader.GetString(6),
                    Direction = reader.GetString(7),
                    ClipFile = reader.IsDBNull(8) ? null : reader.GetString(8),
                    ObservationSource = reader.GetString(9), CropFile = reader.IsDBNull(10) ? null : reader.GetString(10), CropStatus = reader.GetString(11), EvidenceExpiredUtc = ReadOptionalUtc(reader, 12)
                });
            }
        }
        return list;
    }

    public IEnumerable<PlateEvent> GetRecentPlateEvents(int limit)
    {
        var list = new List<PlateEvent>();
        if (_connection == null) return list;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = @"
SELECT Id, TimestampUtc, PlateText, CameraId, Score, Category, Decision, Direction, ClipFile, ObservationSource, CropFile, CropStatus, EvidenceExpiredUtc
FROM PlateEvents ORDER BY Id DESC LIMIT $limit;";
            cmd.Parameters.AddWithValue("$limit", limit);

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new PlateEvent
                {
                    Id = reader.GetInt32(0),
                    TimestampUtc = DateTime.Parse(reader.GetString(1)),
                    PlateText = reader.GetString(2),
                    CameraId = reader.GetString(3),
                    Score = reader.GetDouble(4),
                    Category = reader.GetString(5),
                    Decision = reader.GetString(6),
                    Direction = reader.GetString(7),
                    ClipFile = reader.IsDBNull(8) ? null : reader.GetString(8),
                    ObservationSource = reader.GetString(9), CropFile = reader.IsDBNull(10) ? null : reader.GetString(10), CropStatus = reader.GetString(11), EvidenceExpiredUtc = ReadOptionalUtc(reader, 12)
                });
            }
        }
        return list;
    }

    public PlateEvent? GetPlateEventById(int id)
    {
        if (_connection == null || id <= 0) return null;
        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = @"
SELECT Id, TimestampUtc, PlateText, CameraId, Score, Category, Decision, Direction, ClipFile, ObservationSource, CropFile, CropStatus, EvidenceExpiredUtc
FROM PlateEvents WHERE Id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            using var reader = cmd.ExecuteReader();
            if (!reader.Read()) return null;
            return new PlateEvent
            {
                Id = reader.GetInt32(0), TimestampUtc = DateTime.Parse(reader.GetString(1)),
                PlateText = reader.GetString(2), CameraId = reader.GetString(3),
                Score = reader.GetDouble(4), Category = reader.GetString(5),
                Decision = reader.GetString(6), Direction = reader.GetString(7),
                ClipFile = reader.IsDBNull(8) ? null : reader.GetString(8),
                    ObservationSource = reader.GetString(9), CropFile = reader.IsDBNull(10) ? null : reader.GetString(10), CropStatus = reader.GetString(11), EvidenceExpiredUtc = ReadOptionalUtc(reader, 12)
            };
        }
    }

    public int SavePlateObservation(PlateObservation observation)
    {
        if (_connection == null) throw new IOException("Plate observation storage unavailable.");
        lock (_sync)
        {
            using var tx = _connection.BeginTransaction(deferred: false);
            int id = PlateObservationStore.Save(_connection, tx, observation, false);
            tx.Commit();
            return id;
        }
    }

    public PlateObservationReceipt? GetPlateObservationReceipt(Guid observationId)
    {
        if (_connection == null) throw new IOException("Plate observation storage unavailable.");
        lock (_sync) return PlateObservationStore.Find(_connection, observationId, false);
    }

    public int SavePlateEvent(PlateEvent plateEvent)
    {
        if (_connection == null) return -1;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = @"
INSERT INTO PlateEvents (TimestampUtc, PlateText, CameraId, Score, Category, Decision, Direction, ClipFile, ObservationSource, CropFile, CropStatus)
VALUES ($ts, $plate, $cam, $score, $cat, $dec, $dir, $clip, $source, $crop, $cropStatus);
SELECT last_insert_rowid();";
            cmd.Parameters.AddWithValue("$ts", plateEvent.TimestampUtc.ToString("o"));
            cmd.Parameters.AddWithValue("$plate", plateEvent.PlateText);
            cmd.Parameters.AddWithValue("$cam", plateEvent.CameraId);
            cmd.Parameters.AddWithValue("$score", plateEvent.Score);
            cmd.Parameters.AddWithValue("$cat", plateEvent.Category);
            cmd.Parameters.AddWithValue("$dec", plateEvent.Decision);
            cmd.Parameters.AddWithValue("$dir", plateEvent.Direction);
            cmd.Parameters.AddWithValue("$clip", (object?)plateEvent.ClipFile ?? DBNull.Value);

            cmd.Parameters.AddWithValue("$source", plateEvent.ObservationSource ?? "");
            cmd.Parameters.AddWithValue("$crop", (object?)plateEvent.CropFile ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$cropStatus", plateEvent.CropStatus);

            return Convert.ToInt32(cmd.ExecuteScalar());
        }
    }

    // --- Device Health API ---

    public IEnumerable<DeviceHealth> GetDeviceHealths()
    {
        var list = new List<DeviceHealth>();
        if (_connection == null) return list;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT Id, DeviceId, DeviceType, IsOnline, Fps, Resolution, ReconnectCount, EmptyReads, Details, LastSeenUtc, LastFrameUtc FROM DeviceHealth;";

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new DeviceHealth
                {
                    Id = reader.GetInt32(0),
                    DeviceId = reader.GetString(1),
                    DeviceType = reader.GetString(2),
                    IsOnline = reader.GetInt32(3) != 0,
                    Fps = reader.IsDBNull(4) ? null : reader.GetDouble(4),
                    Resolution = reader.IsDBNull(5) ? null : reader.GetString(5),
                    ReconnectCount = reader.IsDBNull(6) ? null : reader.GetInt32(6),
                    EmptyReads = reader.IsDBNull(7) ? null : reader.GetInt32(7),
                    Details = reader.IsDBNull(8) ? null : reader.GetString(8),
                    LastSeenUtc = DateTime.Parse(reader.GetString(9)),
                    LastFrameUtc = reader.IsDBNull(10) ? null : DateTime.Parse(reader.GetString(10),
                        System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind)
                });
            }
        }
        return list;
    }

    public void SaveDeviceHealth(DeviceHealth health)
    {
        if (_connection == null) return;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = @"
INSERT INTO DeviceHealth (DeviceId, DeviceType, IsOnline, Fps, Resolution, ReconnectCount, EmptyReads, Details, LastSeenUtc, LastFrameUtc)
VALUES ($devId, $type, $online, $fps, $res, $reconnects, $emptyReads, $details, $seen, $lastFrame)
ON CONFLICT(DeviceId) DO UPDATE SET
    DeviceType = excluded.DeviceType,
    IsOnline = excluded.IsOnline,
    Fps = excluded.Fps,
    Resolution = excluded.Resolution,
    ReconnectCount = excluded.ReconnectCount,
    EmptyReads = excluded.EmptyReads,
    Details = excluded.Details,
    LastSeenUtc = excluded.LastSeenUtc,
    LastFrameUtc = COALESCE(excluded.LastFrameUtc, DeviceHealth.LastFrameUtc);";
            
            cmd.Parameters.AddWithValue("$devId", health.DeviceId);
            cmd.Parameters.AddWithValue("$type", health.DeviceType);
            cmd.Parameters.AddWithValue("$online", health.IsOnline ? 1 : 0);
            cmd.Parameters.AddWithValue("$fps", (object?)health.Fps ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$res", (object?)health.Resolution ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$reconnects", (object?)health.ReconnectCount ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$emptyReads", (object?)health.EmptyReads ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$details", (object?)health.Details ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$seen", health.LastSeenUtc.ToString("o"));
            // OPS-2c: null keeps the stored last frame time (COALESCE above).
            cmd.Parameters.AddWithValue("$lastFrame", health.LastFrameUtc is DateTime lastFrame
                ? (lastFrame.Kind == DateTimeKind.Local ? lastFrame.ToUniversalTime() : DateTime.SpecifyKind(lastFrame, DateTimeKind.Utc)).ToString("o")
                : DBNull.Value);

            cmd.ExecuteNonQuery();
        }
    }

    // --- Watchlists API ---

    public IEnumerable<Watchlist> GetWatchlists()
    {
        var list = new List<Watchlist>();
        if (_connection == null) return list;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT Id, Name, AlertLevel, CreatedUtc FROM Watchlists;";

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new Watchlist
                {
                    Id = reader.GetInt32(0),
                    Name = reader.GetString(1),
                    AlertLevel = reader.GetString(2),
                    CreatedUtc = DateTime.Parse(reader.GetString(3))
                });
            }
        }
        return list;
    }

    public IEnumerable<WatchlistEntry> GetWatchlistEntries(int watchlistId)
    {
        var list = new List<WatchlistEntry>();
        if (_connection == null) return list;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT Id, WatchlistId, PersonId, Notes FROM WatchlistEntries WHERE WatchlistId = $wid;";
            cmd.Parameters.AddWithValue("$wid", watchlistId);

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new WatchlistEntry
                {
                    Id = reader.GetInt32(0),
                    WatchlistId = reader.GetInt32(1),
                    PersonId = reader.GetInt32(2),
                    Notes = reader.IsDBNull(3) ? null : reader.GetString(3)
                });
            }
        }
        return list;
    }

    // REC-1 R1b: same rows and the same function as PostgreSQL and the mock.
    public string GetPersonRosterStamp()
    {
        if (_connection == null) return string.Empty;

        var persons = new List<(int Id, string Name, string Status)>();
        var entries = new List<(string Watchlist, int PersonId)>();

        lock (_sync)
        {
            using (var cmd = _connection.CreateCommand())
            {
                cmd.CommandText = "SELECT Id, Name, Status FROM Persons ORDER BY Id;";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    persons.Add((
                        reader.GetInt32(0),
                        reader.IsDBNull(1) ? string.Empty : reader.GetString(1),
                        reader.IsDBNull(2) ? string.Empty : reader.GetString(2)));
                }
            }

            using (var cmd = _connection.CreateCommand())
            {
                cmd.CommandText =
                    "SELECT w.Name, e.PersonId FROM WatchlistEntries e " +
                    "JOIN Watchlists w ON w.Id = e.WatchlistId ORDER BY w.Name, e.PersonId;";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                    entries.Add((reader.GetString(0), reader.GetInt32(1)));
            }
        }

        return CampusGuard.Core.Application.Persons.PersonRosterStamp.Compute(persons, entries);
    }

    public int SaveWatchlistEntry(WatchlistEntry entry)
    {
        if (_connection == null) return -1;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = @"
INSERT INTO WatchlistEntries (WatchlistId, PersonId, Notes)
VALUES ($wid, $pid, $notes);
SELECT last_insert_rowid();";
            cmd.Parameters.AddWithValue("$wid", entry.WatchlistId);
            cmd.Parameters.AddWithValue("$pid", entry.PersonId);
            cmd.Parameters.AddWithValue("$notes", (object?)entry.Notes ?? DBNull.Value);
            return Convert.ToInt32(cmd.ExecuteScalar());
        }
    }

    public void DeleteWatchlistEntriesForPerson(int personId)
    {
        if (_connection == null) return;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "DELETE FROM WatchlistEntries WHERE PersonId = $pid;";
            cmd.Parameters.AddWithValue("$pid", personId);
            cmd.ExecuteNonQuery();
        }
    }

    public ObservationAlertAdmission SaveObservationAlert(Alert alert, string category, TimeProvider clock, string? cameraRuntimeKey = null)
    {
        if (_connection == null) throw new InvalidOperationException("Observation alert storage is unavailable.");
        lock (_sync)
        {
            using var tx = _connection.BeginTransaction(deferred: false);
            var result = ObservationAlertStore.Save(_connection, tx, alert, category, clock, cameraRuntimeKey, postgres: false);
            tx.Commit();
            return result;
        }
    }

    public ObservationAlertGroup? GetObservationAlertGroup(int alertId)
    {
        if (_connection == null) throw new InvalidOperationException("Observation alert storage is unavailable.");
        lock (_sync)
        {
            return ObservationAlertStore.GetGroup(_connection, alertId);
        }
    }

    public IReadOnlyList<AlertObservation> GetAlertObservations(int alertId, int offset = 0, int limit = 50)
    {
        if (_connection == null) throw new InvalidOperationException("Observation alert storage is unavailable.");
        lock (_sync)
        {
            return ObservationAlertStore.GetObservations(_connection, alertId, offset, limit);
        }
    }

    public int SaveAlert(Alert alert)
    {
        if (_connection == null) return -1;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = @"
INSERT INTO Alerts (TimestampUtc, AlertSource, Message, AlertLevel, IsAcknowledged, AccessLogId, PlateEventId)
VALUES ($ts, $src, $msg, $level, $ack, $logId, $plateEventId);
SELECT last_insert_rowid();";
            cmd.Parameters.AddWithValue("$ts", alert.TimestampUtc.ToString("o"));
            cmd.Parameters.AddWithValue("$src", alert.AlertSource);
            cmd.Parameters.AddWithValue("$msg", alert.Message);
            cmd.Parameters.AddWithValue("$level", alert.AlertLevel);
            cmd.Parameters.AddWithValue("$ack", alert.IsAcknowledged ? 1 : 0);
            cmd.Parameters.AddWithValue("$logId", (object?)alert.AccessLogId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$plateEventId", (object?)alert.PlateEventId ?? DBNull.Value);

            return Convert.ToInt32(cmd.ExecuteScalar());
        }
    }

    public IEnumerable<Alert> GetRecentAlerts(int limit)
    {
        var list = new List<Alert>();
        if (_connection == null) return list;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT Id, TimestampUtc, AlertSource, Message, AlertLevel, IsAcknowledged, AccessLogId, PlateEventId FROM Alerts ORDER BY Id DESC LIMIT $limit;";
            cmd.Parameters.AddWithValue("$limit", limit);

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new Alert
                {
                    Id = reader.GetInt32(0),
                    TimestampUtc = DateTime.Parse(reader.GetString(1)),
                    AlertSource = reader.GetString(2),
                    Message = reader.GetString(3),
                    AlertLevel = reader.GetString(4),
                    IsAcknowledged = reader.GetInt32(5) != 0,
                    AccessLogId = reader.IsDBNull(6) ? null : reader.GetInt32(6), PlateEventId = reader.IsDBNull(7) ? null : reader.GetInt32(7)
                });
            }
        }
        return list;
    }

    public bool AcknowledgeAlert(int alertId)
    {
        if (_connection == null) return false;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "UPDATE Alerts SET IsAcknowledged = 1 WHERE Id = $id;";
            cmd.Parameters.AddWithValue("$id", alertId);
            return cmd.ExecuteNonQuery() > 0;
        }
    }

    public Alert? GetAlertById(int alertId)
    {
        if (_connection == null || alertId <= 0) return null;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT Id, TimestampUtc, AlertSource, Message, AlertLevel, IsAcknowledged, AccessLogId, PlateEventId FROM Alerts WHERE Id = $id;";
            cmd.Parameters.AddWithValue("$id", alertId);

            using var reader = cmd.ExecuteReader();
            return reader.Read() ? ReadAlert(reader) : null;
        }
    }

    private static Alert ReadAlert(Microsoft.Data.Sqlite.SqliteDataReader reader) => new()
    {
        Id = reader.GetInt32(0),
        TimestampUtc = DateTime.Parse(reader.GetString(1)),
        AlertSource = reader.GetString(2),
        Message = reader.GetString(3),
        AlertLevel = reader.GetString(4),
        IsAcknowledged = reader.GetInt32(5) != 0,
        AccessLogId = reader.IsDBNull(6) ? null : reader.GetInt32(6), PlateEventId = reader.IsDBNull(7) ? null : reader.GetInt32(7)
    };

    // --- Incident Management (P4a) ---

    public IEnumerable<Incident> GetIncidents(int limit)
    {
        var list = new List<Incident>();
        if (_connection == null) return list;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = @"
SELECT Id, IncidentNumber, Title, Description, Category, Severity, Status,
       AssignedTo, CreatedBy, CreatedUtc, UpdatedUtc, ResolvedUtc, ResolutionSummary
FROM Incidents ORDER BY UpdatedUtc DESC, Id DESC LIMIT $limit;";
            cmd.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 1000));

            using var reader = cmd.ExecuteReader();
            while (reader.Read()) list.Add(ReadIncident(reader));
        }
        return list;
    }

    public Incident? GetIncidentById(int id)
    {
        if (_connection == null || id <= 0) return null;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = @"
SELECT Id, IncidentNumber, Title, Description, Category, Severity, Status,
       AssignedTo, CreatedBy, CreatedUtc, UpdatedUtc, ResolvedUtc, ResolutionSummary
FROM Incidents WHERE Id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            using var reader = cmd.ExecuteReader();
            return reader.Read() ? ReadIncident(reader) : null;
        }
    }

    public Incident? GetIncidentByLink(string linkType, int referenceId, string referenceKey)
    {
        if (_connection == null || string.IsNullOrWhiteSpace(linkType)) return null;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = @"
SELECT i.Id, i.IncidentNumber, i.Title, i.Description, i.Category, i.Severity, i.Status,
       i.AssignedTo, i.CreatedBy, i.CreatedUtc, i.UpdatedUtc, i.ResolvedUtc, i.ResolutionSummary
FROM Incidents i
INNER JOIN IncidentLinks l ON l.IncidentId = i.Id
WHERE l.LinkType = $type AND l.ReferenceId = $refId AND l.ReferenceKey = $refKey
ORDER BY i.Id DESC LIMIT 1;";
            cmd.Parameters.AddWithValue("$type", linkType.Trim());
            cmd.Parameters.AddWithValue("$refId", Math.Max(0, referenceId));
            cmd.Parameters.AddWithValue("$refKey", (referenceKey ?? "").Trim());
            using var reader = cmd.ExecuteReader();
            return reader.Read() ? ReadIncident(reader) : null;
        }
    }

    public int SaveIncident(Incident incident)
    {
        if (_connection == null) return -1;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            if (incident.Id <= 0)
            {
                cmd.CommandText = @"
INSERT INTO Incidents
(IncidentNumber, Title, Description, Category, Severity, Status, AssignedTo, CreatedBy,
 CreatedUtc, UpdatedUtc, ResolvedUtc, ResolutionSummary)
VALUES
($number, $title, $description, $category, $severity, $status, $assigned, $createdBy,
 $created, $updated, $resolved, $resolution);
SELECT last_insert_rowid();";
            }
            else
            {
                cmd.CommandText = @"
UPDATE Incidents SET
    IncidentNumber = $number, Title = $title, Description = $description,
    Category = $category, Severity = $severity, Status = $status,
    AssignedTo = $assigned, CreatedBy = $createdBy, UpdatedUtc = $updated,
    ResolvedUtc = $resolved, ResolutionSummary = $resolution
WHERE Id = $id;
SELECT CASE WHEN changes() > 0 THEN $id ELSE -1 END;";
                cmd.Parameters.AddWithValue("$id", incident.Id);
            }

            cmd.Parameters.AddWithValue("$number", incident.IncidentNumber);
            cmd.Parameters.AddWithValue("$title", incident.Title);
            cmd.Parameters.AddWithValue("$description", incident.Description ?? "");
            cmd.Parameters.AddWithValue("$category", incident.Category);
            cmd.Parameters.AddWithValue("$severity", incident.Severity);
            cmd.Parameters.AddWithValue("$status", incident.Status);
            cmd.Parameters.AddWithValue("$assigned", incident.AssignedTo ?? "");
            cmd.Parameters.AddWithValue("$createdBy", incident.CreatedBy ?? "");
            cmd.Parameters.AddWithValue("$created", incident.CreatedUtc.ToString("o"));
            cmd.Parameters.AddWithValue("$updated", incident.UpdatedUtc.ToString("o"));
            cmd.Parameters.AddWithValue("$resolved", (object?)incident.ResolvedUtc?.ToString("o") ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$resolution", incident.ResolutionSummary ?? "");
            return Convert.ToInt32(cmd.ExecuteScalar());
        }
    }

    public bool DeleteIncident(int id)
    {
        if (_connection == null || id <= 0) return false;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "DELETE FROM Incidents WHERE Id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            return cmd.ExecuteNonQuery() > 0;
        }
    }

    public IEnumerable<IncidentLink> GetIncidentLinks(int incidentId)
    {
        var list = new List<IncidentLink>();
        if (_connection == null || incidentId <= 0) return list;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = @"
SELECT Id, IncidentId, LinkType, ReferenceId, ReferenceKey, DisplayLabel, CreatedUtc
FROM IncidentLinks WHERE IncidentId = $id ORDER BY Id;";
            cmd.Parameters.AddWithValue("$id", incidentId);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new IncidentLink
                {
                    Id = reader.GetInt32(0),
                    IncidentId = reader.GetInt32(1),
                    LinkType = reader.GetString(2),
                    ReferenceId = reader.GetInt32(3),
                    ReferenceKey = reader.GetString(4),
                    DisplayLabel = reader.GetString(5),
                    CreatedUtc = DateTime.Parse(reader.GetString(6))
                });
            }
        }
        return list;
    }

    public int SaveIncidentLink(IncidentLink link)
    {
        if (_connection == null) return -1;

        lock (_sync)
        {
            using var transaction = _connection.BeginTransaction(deferred: false);
            using var cmd = _connection.CreateCommand();
            cmd.Transaction = transaction;
            cmd.CommandText = @"
INSERT OR IGNORE INTO IncidentLinks
(IncidentId, LinkType, ReferenceId, ReferenceKey, DisplayLabel, CreatedUtc)
VALUES ($incident, $type, $refId, $refKey, $label, $created);
SELECT CASE WHEN changes() > 0 THEN last_insert_rowid() ELSE -1 END;";
            cmd.Parameters.AddWithValue("$incident", link.IncidentId);
            cmd.Parameters.AddWithValue("$type", link.LinkType);
            cmd.Parameters.AddWithValue("$refId", Math.Max(0, link.ReferenceId));
            cmd.Parameters.AddWithValue("$refKey", link.ReferenceKey ?? "");
            cmd.Parameters.AddWithValue("$label", link.DisplayLabel ?? "");
            cmd.Parameters.AddWithValue("$created", link.CreatedUtc.ToString("o"));
            int result = Convert.ToInt32(cmd.ExecuteScalar());
            if (link.LinkType == "Alert") IncidentGroupEvidenceStore.Synchronize(_connection, transaction, link.ReferenceId, false);
            transaction.Commit();
            return result;
        }
    }

    public bool ReplaceIncidentLink(int incidentId, string linkType, IncidentLink? replacement)
    {
        if (_connection == null || incidentId <= 0 || string.IsNullOrWhiteSpace(linkType)) return false;

        lock (_sync)
        {
            using var transaction = _connection.BeginTransaction(deferred: false);
            try
            {
                using (var delete = _connection.CreateCommand())
                {
                    delete.Transaction = transaction;
                    delete.CommandText = "DELETE FROM IncidentLinks WHERE IncidentId = $incident AND LinkType = $type;";
                    delete.Parameters.AddWithValue("$incident", incidentId);
                    delete.Parameters.AddWithValue("$type", linkType);
                    delete.ExecuteNonQuery();
                }

                if (replacement != null)
                {
                    using var insert = _connection.CreateCommand();
                    insert.Transaction = transaction;
                    insert.CommandText = @"
INSERT INTO IncidentLinks
(IncidentId, LinkType, ReferenceId, ReferenceKey, DisplayLabel, CreatedUtc)
VALUES ($incident, $type, $refId, $refKey, $label, $created);";
                    insert.Parameters.AddWithValue("$incident", incidentId);
                    insert.Parameters.AddWithValue("$type", linkType);
                    insert.Parameters.AddWithValue("$refId", Math.Max(0, replacement.ReferenceId));
                    insert.Parameters.AddWithValue("$refKey", replacement.ReferenceKey ?? "");
                    insert.Parameters.AddWithValue("$label", replacement.DisplayLabel ?? "");
                    insert.Parameters.AddWithValue("$created", replacement.CreatedUtc.ToString("o"));
                    insert.ExecuteNonQuery();
                }

                transaction.Commit();
                return true;
            }
            catch
            {
                transaction.Rollback();
                return false;
            }
        }
    }

    public IEnumerable<IncidentNote> GetIncidentNotes(int incidentId)
    {
        var list = new List<IncidentNote>();
        if (_connection == null || incidentId <= 0) return list;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = @"
SELECT Id, IncidentId, NoteType, Text, CreatedBy, CreatedUtc
FROM IncidentNotes WHERE IncidentId = $id ORDER BY Id DESC;";
            cmd.Parameters.AddWithValue("$id", incidentId);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new IncidentNote
                {
                    Id = reader.GetInt32(0),
                    IncidentId = reader.GetInt32(1),
                    NoteType = reader.GetString(2),
                    Text = reader.GetString(3),
                    CreatedBy = reader.GetString(4),
                    CreatedUtc = DateTime.Parse(reader.GetString(5))
                });
            }
        }
        return list;
    }

    public int SaveIncidentNote(IncidentNote note)
    {
        if (_connection == null) return -1;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = @"
INSERT INTO IncidentNotes (IncidentId, NoteType, Text, CreatedBy, CreatedUtc)
VALUES ($incident, $type, $text, $createdBy, $created);
SELECT last_insert_rowid();";
            cmd.Parameters.AddWithValue("$incident", note.IncidentId);
            cmd.Parameters.AddWithValue("$type", note.NoteType ?? "Comment");
            cmd.Parameters.AddWithValue("$text", note.Text);
            cmd.Parameters.AddWithValue("$createdBy", note.CreatedBy ?? "");
            cmd.Parameters.AddWithValue("$created", note.CreatedUtc.ToString("o"));
            return Convert.ToInt32(cmd.ExecuteScalar());
        }
    }

    public IEnumerable<IncidentEvidence> GetIncidentEvidence(int incidentId)
    {
        var list = new List<IncidentEvidence>();
        if (_connection == null || incidentId <= 0) return list;
        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = @"SELECT Id, IncidentId, EvidenceType, StorageArea, FileName, SourceType, SourceId, DisplayName, Status, Sha256, FileSizeBytes, HoldReason, HeldBy, HeldUtc, ReleasedBy, ReleasedUtc, ReleaseReason, CreatedUtc, UpdatedUtc FROM IncidentEvidence WHERE IncidentId=$id ORDER BY Id DESC;";
            cmd.Parameters.AddWithValue("$id", incidentId);
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) list.Add(ReadIncidentEvidence(reader));
        }
        return list;
    }

    public IncidentEvidence? GetIncidentEvidenceById(int id)
    {
        if (_connection == null || id <= 0) return null;
        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = @"SELECT Id, IncidentId, EvidenceType, StorageArea, FileName, SourceType, SourceId, DisplayName, Status, Sha256, FileSizeBytes, HoldReason, HeldBy, HeldUtc, ReleasedBy, ReleasedUtc, ReleaseReason, CreatedUtc, UpdatedUtc FROM IncidentEvidence WHERE Id=$id;";
            cmd.Parameters.AddWithValue("$id", id);
            using var reader = cmd.ExecuteReader();
            return reader.Read() ? ReadIncidentEvidence(reader) : null;
        }
    }

    public IEnumerable<IncidentEvidence> GetActiveIncidentEvidenceHolds()
    {
        var list = new List<IncidentEvidence>();
        if (_connection == null) return list;
        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = @"SELECT Id, IncidentId, EvidenceType, StorageArea, FileName, SourceType, SourceId, DisplayName, Status, Sha256, FileSizeBytes, HoldReason, HeldBy, HeldUtc, ReleasedBy, ReleasedUtc, ReleaseReason, CreatedUtc, UpdatedUtc FROM IncidentEvidence WHERE Status IN ('Pending','Held');";
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) list.Add(ReadIncidentEvidence(reader));
        }
        return list;
    }

    public int SaveIncidentEvidence(IncidentEvidence e)
    {
        if (_connection == null) return -1;
        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            if (e.Id <= 0)
            {
                cmd.CommandText = @"INSERT OR IGNORE INTO IncidentEvidence (IncidentId,EvidenceType,StorageArea,FileName,SourceType,SourceId,DisplayName,Status,Sha256,FileSizeBytes,HoldReason,HeldBy,HeldUtc,ReleasedBy,ReleasedUtc,ReleaseReason,CreatedUtc,UpdatedUtc) VALUES ($incident,$type,$area,$file,$sourceType,$sourceId,$display,$status,$sha,$size,$reason,$heldBy,$heldUtc,$releasedBy,$releasedUtc,$releaseReason,$created,$updated); SELECT CASE WHEN changes()>0 THEN last_insert_rowid() ELSE (SELECT Id FROM IncidentEvidence WHERE IncidentId=$incident AND StorageArea=$area AND FileName=$file) END;";
            }
            else
            {
                cmd.CommandText = @"UPDATE IncidentEvidence SET EvidenceType=$type,StorageArea=$area,FileName=$file,SourceType=$sourceType,SourceId=$sourceId,DisplayName=$display,Status=$status,Sha256=$sha,FileSizeBytes=$size,HoldReason=$reason,HeldBy=$heldBy,HeldUtc=$heldUtc,ReleasedBy=$releasedBy,ReleasedUtc=$releasedUtc,ReleaseReason=$releaseReason,UpdatedUtc=$updated WHERE Id=$id; SELECT CASE WHEN changes()>0 THEN $id ELSE -1 END;";
                cmd.Parameters.AddWithValue("$id", e.Id);
            }
            cmd.Parameters.AddWithValue("$incident", e.IncidentId); cmd.Parameters.AddWithValue("$type", e.EvidenceType); cmd.Parameters.AddWithValue("$area", e.StorageArea); cmd.Parameters.AddWithValue("$file", e.FileName); cmd.Parameters.AddWithValue("$sourceType", e.SourceType ?? ""); cmd.Parameters.AddWithValue("$sourceId", e.SourceId); cmd.Parameters.AddWithValue("$display", e.DisplayName ?? ""); cmd.Parameters.AddWithValue("$status", e.Status); cmd.Parameters.AddWithValue("$sha", e.Sha256 ?? ""); cmd.Parameters.AddWithValue("$size", e.FileSizeBytes); cmd.Parameters.AddWithValue("$reason", e.HoldReason ?? ""); cmd.Parameters.AddWithValue("$heldBy", e.HeldBy ?? ""); cmd.Parameters.AddWithValue("$heldUtc", e.HeldUtc.ToString("o")); cmd.Parameters.AddWithValue("$releasedBy", e.ReleasedBy ?? ""); cmd.Parameters.AddWithValue("$releasedUtc", (object?)e.ReleasedUtc?.ToString("o") ?? DBNull.Value); cmd.Parameters.AddWithValue("$releaseReason", e.ReleaseReason ?? ""); cmd.Parameters.AddWithValue("$created", e.CreatedUtc.ToString("o")); cmd.Parameters.AddWithValue("$updated", e.UpdatedUtc.ToString("o"));
            return Convert.ToInt32(cmd.ExecuteScalar());
        }
    }

    private static IncidentEvidence ReadIncidentEvidence(Microsoft.Data.Sqlite.SqliteDataReader r) => new()
    {
        Id=r.GetInt32(0), IncidentId=r.GetInt32(1), EvidenceType=r.GetString(2), StorageArea=r.GetString(3), FileName=r.GetString(4), SourceType=r.GetString(5), SourceId=r.GetInt32(6), DisplayName=r.GetString(7), Status=r.GetString(8), Sha256=r.GetString(9), FileSizeBytes=r.GetInt64(10), HoldReason=r.GetString(11), HeldBy=r.GetString(12), HeldUtc=DateTime.Parse(r.GetString(13)), ReleasedBy=r.GetString(14), ReleasedUtc=r.IsDBNull(15)?null:DateTime.Parse(r.GetString(15)), ReleaseReason=r.GetString(16), CreatedUtc=DateTime.Parse(r.GetString(17)), UpdatedUtc=DateTime.Parse(r.GetString(18))
    };

    private static Incident ReadIncident(Microsoft.Data.Sqlite.SqliteDataReader reader) => new()
    {
        Id = reader.GetInt32(0),
        IncidentNumber = reader.GetString(1),
        Title = reader.GetString(2),
        Description = reader.GetString(3),
        Category = reader.GetString(4),
        Severity = reader.GetString(5),
        Status = reader.GetString(6),
        AssignedTo = reader.GetString(7),
        CreatedBy = reader.GetString(8),
        CreatedUtc = DateTime.Parse(reader.GetString(9)),
        UpdatedUtc = DateTime.Parse(reader.GetString(10)),
        ResolvedUtc = reader.IsDBNull(11) ? null : DateTime.Parse(reader.GetString(11)),
        ResolutionSummary = reader.GetString(12)
    };

    // --- Transactional Outbox API ---

    public void SaveOutboxMessage(OutboxMessage message)
    {
        if (_connection == null) return;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = @"
INSERT INTO OutboxMessages (Id, Type, Content, CreatedUtc)
VALUES ($id, $type, $content, $created);";
            cmd.Parameters.AddWithValue("$id", message.Id.ToString());
            cmd.Parameters.AddWithValue("$type", message.Type);
            cmd.Parameters.AddWithValue("$content", message.Content);
            cmd.Parameters.AddWithValue("$created", message.CreatedUtc.ToString("o"));
            cmd.ExecuteNonQuery();
        }
    }

    public IEnumerable<OutboxMessage> GetUnprocessedOutboxMessages()
    {
        var list = new List<OutboxMessage>();
        if (_connection == null) return list;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT Id, Type, Content, CreatedUtc FROM OutboxMessages WHERE ProcessedUtc IS NULL;";

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new OutboxMessage
                {
                    Id = Guid.Parse(reader.GetString(0)),
                    Type = reader.GetString(1),
                    Content = reader.GetString(2),
                    CreatedUtc = DateTime.Parse(reader.GetString(3))
                });
            }
        }
        return list;
    }

    public void MarkOutboxMessageProcessed(Guid id, string? error)
    {
        if (_connection == null) return;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "UPDATE OutboxMessages SET ProcessedUtc = $now, Error = $err WHERE Id = $id;";
            cmd.Parameters.AddWithValue("$now", DateTime.UtcNow.ToString("o"));
            cmd.Parameters.AddWithValue("$err", (object?)error ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$id", id.ToString());
            cmd.ExecuteNonQuery();
        }
    }

    // --- Helpers ---

    private static byte[] ToBytes(float[] values)
    {
        var bytes = new byte[values.Length * sizeof(float)];
        Buffer.BlockCopy(values, 0, bytes, 0, bytes.Length);
        return bytes;
    }

    private static float[] ToFloats(byte[] bytes)
    {
        var values = new float[bytes.Length / sizeof(float)];
        Buffer.BlockCopy(bytes, 0, values, 0, values.Length * sizeof(float));
        return values;
    }

    public IEnumerable<RestrictedArea> GetRestrictedAreas()
    {
        var list = new List<RestrictedArea>();
        if (_connection == null) return list;
        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT Id, Name, Description, Enabled FROM RestrictedAreas ORDER BY Name;";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new RestrictedArea
                {
                    Id = reader.GetInt32(0),
                    Name = reader.GetString(1),
                    Description = reader.GetString(2),
                    Enabled = reader.GetInt32(3) == 1
                });
            }
        }
        return list;
    }

    public int SaveRestrictedArea(RestrictedArea area)
    {
        if (_connection == null) return 0;
        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            if (area.Id > 0)
            {
                cmd.CommandText = "UPDATE RestrictedAreas SET Name = $n, Description = $d, Enabled = $e WHERE Id = $id;";
                cmd.Parameters.AddWithValue("$id", area.Id);
            }
            else
            {
                cmd.CommandText = "INSERT INTO RestrictedAreas (Name, Description, Enabled) VALUES ($n, $d, $e); SELECT last_insert_rowid();";
            }
            cmd.Parameters.AddWithValue("$n", area.Name);
            cmd.Parameters.AddWithValue("$d", area.Description ?? "");
            cmd.Parameters.AddWithValue("$e", area.Enabled ? 1 : 0);

            if (area.Id > 0) { cmd.ExecuteNonQuery(); return area.Id; }
            return Convert.ToInt32(cmd.ExecuteScalar());
        }
    }

    public void DeleteRestrictedArea(int id)
    {
        if (_connection == null) return;
        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "DELETE FROM RestrictedAreaMembers WHERE AreaId = $id; DELETE FROM RestrictedAreas WHERE Id = $id; UPDATE Cameras SET RestrictedAreaId = NULL WHERE RestrictedAreaId = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
    }

    public IEnumerable<int> GetRestrictedAreaMembers(int areaId)
    {
        var list = new List<int>();
        if (_connection == null) return list;
        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT PersonId FROM RestrictedAreaMembers WHERE AreaId = $id;";
            cmd.Parameters.AddWithValue("$id", areaId);
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) list.Add(reader.GetInt32(0));
        }
        return list;
    }

    public void SetRestrictedAreaMembers(int areaId, IEnumerable<int> personIds)
    {
        if (_connection == null) return;
        lock (_sync)
        {
            using var del = _connection.CreateCommand();
            del.CommandText = "DELETE FROM RestrictedAreaMembers WHERE AreaId = $id;";
            del.Parameters.AddWithValue("$id", areaId);
            del.ExecuteNonQuery();

            foreach (int pid in personIds.Distinct())
            {
                using var ins = _connection.CreateCommand();
                ins.CommandText = "INSERT INTO RestrictedAreaMembers (AreaId, PersonId) VALUES ($a, $p);";
                ins.Parameters.AddWithValue("$a", areaId);
                ins.Parameters.AddWithValue("$p", pid);
                ins.ExecuteNonQuery();
            }
        }
    }

    public IEnumerable<AccessProfile> GetAccessProfiles()
    {
        var list = new List<AccessProfile>();
        if (_connection == null) return list;
        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = @"SELECT Id, Name, Description, Enabled, SubjectType, SubjectId, SubjectKey,
ValidFromUtc, ValidUntilUtc, Priority, CreatedUtc, UpdatedUtc
FROM AccessProfiles ORDER BY Priority, Name;";
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) list.Add(ReadAccessProfile(reader));
        }
        return list;
    }

    public AccessProfile? GetAccessProfileById(int id)
    {
        if (_connection == null) return null;
        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = @"SELECT Id, Name, Description, Enabled, SubjectType, SubjectId, SubjectKey,
ValidFromUtc, ValidUntilUtc, Priority, CreatedUtc, UpdatedUtc
FROM AccessProfiles WHERE Id = $id LIMIT 1;";
            cmd.Parameters.AddWithValue("$id", id);
            using var reader = cmd.ExecuteReader();
            return reader.Read() ? ReadAccessProfile(reader) : null;
        }
    }

    public IEnumerable<AccessProfileTarget> GetAccessProfileTargets(int accessProfileId)
    {
        var list = new List<AccessProfileTarget>();
        if (_connection == null) return list;
        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT Id, AccessProfileId, TargetType, TargetKey FROM AccessProfileTargets WHERE AccessProfileId = $id ORDER BY TargetType, TargetKey;";
            cmd.Parameters.AddWithValue("$id", accessProfileId);
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) list.Add(new AccessProfileTarget
            {
                Id = reader.GetInt32(0), AccessProfileId = reader.GetInt32(1),
                TargetType = reader.GetString(2), TargetKey = reader.GetString(3)
            });
        }
        return list;
    }

    public IEnumerable<AccessScheduleWindow> GetAccessScheduleWindows(int accessProfileId)
    {
        var list = new List<AccessScheduleWindow>();
        if (_connection == null) return list;
        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT Id, AccessProfileId, DayOfWeek, StartMinute, EndMinute FROM AccessScheduleWindows WHERE AccessProfileId = $id ORDER BY DayOfWeek, StartMinute;";
            cmd.Parameters.AddWithValue("$id", accessProfileId);
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) list.Add(new AccessScheduleWindow
            {
                Id = reader.GetInt32(0), AccessProfileId = reader.GetInt32(1),
                DayOfWeek = reader.GetInt32(2), StartMinute = reader.GetInt32(3), EndMinute = reader.GetInt32(4)
            });
        }
        return list;
    }

    public IEnumerable<AccessBlackoutDate> GetAccessBlackoutDates(int accessProfileId)
    {
        var list = new List<AccessBlackoutDate>();
        if (_connection == null) return list;
        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT Id, AccessProfileId, DateUtc, Reason FROM AccessBlackoutDates WHERE AccessProfileId = $id ORDER BY DateUtc;";
            cmd.Parameters.AddWithValue("$id", accessProfileId);
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) list.Add(new AccessBlackoutDate
            {
                Id = reader.GetInt32(0), AccessProfileId = reader.GetInt32(1),
                DateUtc = ParseUtc(reader.GetString(2)), Reason = reader.GetString(3)
            });
        }
        return list;
    }

    public int SaveAccessProfileBundle(
        AccessProfile profile,
        IEnumerable<AccessProfileTarget> targets,
        IEnumerable<AccessScheduleWindow> schedules,
        IEnumerable<AccessBlackoutDate> blackouts)
    {
        if (_connection == null) return 0;
        lock (_sync)
        {
            using var tx = _connection.BeginTransaction();
            int id = profile.Id;
            if (id > 0)
            {
                using var update = _connection.CreateCommand();
                update.Transaction = tx;
                update.CommandText = @"UPDATE AccessProfiles SET Name=$n, Description=$d, Enabled=$e,
SubjectType=$st, SubjectId=$sid, SubjectKey=$sk, ValidFromUtc=$vf, ValidUntilUtc=$vu,
Priority=$p, UpdatedUtc=$uu WHERE Id=$id;";
                AddAccessProfileParameters(update, profile);
                update.Parameters.AddWithValue("$id", id);
                if (update.ExecuteNonQuery() != 1) { tx.Rollback(); return 0; }
            }
            else
            {
                using var insert = _connection.CreateCommand();
                insert.Transaction = tx;
                insert.CommandText = @"INSERT INTO AccessProfiles
(Name,Description,Enabled,SubjectType,SubjectId,SubjectKey,ValidFromUtc,ValidUntilUtc,Priority,CreatedUtc,UpdatedUtc)
VALUES($n,$d,$e,$st,$sid,$sk,$vf,$vu,$p,$cu,$uu); SELECT last_insert_rowid();";
                AddAccessProfileParameters(insert, profile);
                id = Convert.ToInt32(insert.ExecuteScalar());
            }

            using (var clear = _connection.CreateCommand())
            {
                clear.Transaction = tx;
                clear.CommandText = @"DELETE FROM AccessProfileTargets WHERE AccessProfileId=$id;
DELETE FROM AccessScheduleWindows WHERE AccessProfileId=$id;
DELETE FROM AccessBlackoutDates WHERE AccessProfileId=$id;";
                clear.Parameters.AddWithValue("$id", id);
                clear.ExecuteNonQuery();
            }

            foreach (var target in targets.DistinctBy(t => $"{t.TargetType}|{t.TargetKey}", StringComparer.OrdinalIgnoreCase))
            {
                using var cmd = _connection.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "INSERT INTO AccessProfileTargets(AccessProfileId,TargetType,TargetKey) VALUES($id,$t,$k);";
                cmd.Parameters.AddWithValue("$id", id);
                cmd.Parameters.AddWithValue("$t", target.TargetType);
                cmd.Parameters.AddWithValue("$k", target.TargetKey);
                cmd.ExecuteNonQuery();
            }

            foreach (var window in schedules.DistinctBy(w => $"{w.DayOfWeek}|{w.StartMinute}|{w.EndMinute}"))
            {
                using var cmd = _connection.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "INSERT INTO AccessScheduleWindows(AccessProfileId,DayOfWeek,StartMinute,EndMinute) VALUES($id,$d,$s,$e);";
                cmd.Parameters.AddWithValue("$id", id);
                cmd.Parameters.AddWithValue("$d", window.DayOfWeek);
                cmd.Parameters.AddWithValue("$s", window.StartMinute);
                cmd.Parameters.AddWithValue("$e", window.EndMinute);
                cmd.ExecuteNonQuery();
            }

            foreach (var blackout in blackouts.DistinctBy(b => b.DateUtc.Date))
            {
                using var cmd = _connection.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "INSERT INTO AccessBlackoutDates(AccessProfileId,DateUtc,Reason) VALUES($id,$date,$r);";
                cmd.Parameters.AddWithValue("$id", id);
                cmd.Parameters.AddWithValue("$date", DateTime.SpecifyKind(blackout.DateUtc.Date, DateTimeKind.Utc).ToString("o"));
                cmd.Parameters.AddWithValue("$r", blackout.Reason ?? "");
                cmd.ExecuteNonQuery();
            }

            tx.Commit();
            return id;
        }
    }

    public bool DeleteAccessProfile(int id)
    {
        if (_connection == null) return false;
        lock (_sync)
        {
            using var tx = _connection.BeginTransaction();
            using var cmd = _connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"DELETE FROM AccessProfileTargets WHERE AccessProfileId=$id;
DELETE FROM AccessScheduleWindows WHERE AccessProfileId=$id;
DELETE FROM AccessBlackoutDates WHERE AccessProfileId=$id;
DELETE FROM AccessProfiles WHERE Id=$id;";
            cmd.Parameters.AddWithValue("$id", id);
            int changed = cmd.ExecuteNonQuery();
            tx.Commit();
            return changed > 0;
        }
    }

    private static AccessProfile ReadAccessProfile(SqliteDataReader reader) => new()
    {
        Id = reader.GetInt32(0), Name = reader.GetString(1), Description = reader.GetString(2),
        Enabled = reader.GetInt32(3) == 1, SubjectType = reader.GetString(4),
        SubjectId = reader.IsDBNull(5) ? null : reader.GetInt32(5), SubjectKey = reader.GetString(6),
        ValidFromUtc = reader.IsDBNull(7) ? null : ParseUtc(reader.GetString(7)),
        ValidUntilUtc = reader.IsDBNull(8) ? null : ParseUtc(reader.GetString(8)),
        Priority = reader.GetInt32(9), CreatedUtc = ParseUtc(reader.GetString(10)),
        UpdatedUtc = ParseUtc(reader.GetString(11))
    };

    private static void AddAccessProfileParameters(SqliteCommand cmd, AccessProfile profile)
    {
        cmd.Parameters.AddWithValue("$n", profile.Name);
        cmd.Parameters.AddWithValue("$d", profile.Description ?? "");
        cmd.Parameters.AddWithValue("$e", profile.Enabled ? 1 : 0);
        cmd.Parameters.AddWithValue("$st", profile.SubjectType);
        cmd.Parameters.AddWithValue("$sid", (object?)profile.SubjectId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$sk", profile.SubjectKey ?? "");
        cmd.Parameters.AddWithValue("$vf", profile.ValidFromUtc.HasValue ? profile.ValidFromUtc.Value.ToUniversalTime().ToString("o") : DBNull.Value);
        cmd.Parameters.AddWithValue("$vu", profile.ValidUntilUtc.HasValue ? profile.ValidUntilUtc.Value.ToUniversalTime().ToString("o") : DBNull.Value);
        cmd.Parameters.AddWithValue("$p", profile.Priority);
        cmd.Parameters.AddWithValue("$cu", profile.CreatedUtc.ToUniversalTime().ToString("o"));
        cmd.Parameters.AddWithValue("$uu", profile.UpdatedUtc.ToUniversalTime().ToString("o"));
    }

    private static DateTime ParseUtc(string value) =>
        DateTime.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind).ToUniversalTime();

    public IEnumerable<CameraDevice> GetCameras()
    {
        var list = new List<CameraDevice>();
        if (_connection == null) return list;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT Id, Name, Source, Enabled, ShowPreview, Direction, Purpose, OperationalPurpose, IsEntryExitSource, AssociatedAccessPointId, RestrictedAreaId, DoorControllerId, SourceCredential FROM Cameras;";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new CameraDevice
                {
                    Id = reader.GetInt32(0),
                    Name = reader.GetString(1),
                    Source = reader.GetString(2),
                    Enabled = reader.GetInt32(3) == 1,
                    ShowPreview = reader.GetInt32(4) == 1,
                    Direction = reader.GetString(5),
                    Purpose = reader.GetString(6),
                    OperationalPurpose = reader.GetString(7),
                    IsEntryExitSource = reader.GetInt32(8) == 1,
                    AssociatedAccessPointId = reader.GetString(9),
                    RestrictedAreaId = reader.IsDBNull(10) ? null : reader.GetInt32(10),
                    DoorControllerId = reader.IsDBNull(11) ? "" : reader.GetString(11),
                    SourceCredential = reader.IsDBNull(12) ? "" : reader.GetString(12)
                });
            }
        }
        return list;
    }

    public int SaveCamera(CameraDevice camera)
    {
        CampusGuard.Core.Domain.Common.CameraCredentialFormat.EnsureStorable(camera);
        if (_connection == null) return 0;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            if (camera.Id > 0)
            {
                cmd.CommandText = @"
                    UPDATE Cameras 
                    SET Name = $name, Source = $source, Enabled = $enabled, ShowPreview = $show, Direction = $dir, Purpose = $pur, OperationalPurpose = $opur, IsEntryExitSource = $eesrc, AssociatedAccessPointId = $assoc, RestrictedAreaId = $raid, DoorControllerId = $door, SourceCredential = $cred 
                    WHERE Id = $id;";
                cmd.Parameters.AddWithValue("$id", camera.Id);
            }
            else
            {
                cmd.CommandText = @"
                    INSERT INTO Cameras (Name, Source, Enabled, ShowPreview, Direction, Purpose, OperationalPurpose, IsEntryExitSource, AssociatedAccessPointId, RestrictedAreaId, DoorControllerId, SourceCredential) 
                    VALUES ($name, $source, $enabled, $show, $dir, $pur, $opur, $eesrc, $assoc, $raid, $door, $cred);
                    SELECT last_insert_rowid();";
            }
            cmd.Parameters.AddWithValue("$name", camera.Name);
            cmd.Parameters.AddWithValue("$source", camera.Source);
            cmd.Parameters.AddWithValue("$enabled", camera.Enabled ? 1 : 0);
            cmd.Parameters.AddWithValue("$show", camera.ShowPreview ? 1 : 0);
            cmd.Parameters.AddWithValue("$dir", camera.Direction);
            cmd.Parameters.AddWithValue("$pur", camera.Purpose);
            cmd.Parameters.AddWithValue("$opur", camera.OperationalPurpose);
            cmd.Parameters.AddWithValue("$eesrc", camera.IsEntryExitSource ? 1 : 0);
            cmd.Parameters.AddWithValue("$assoc", camera.AssociatedAccessPointId ?? "");
            cmd.Parameters.AddWithValue("$raid", (object?)camera.RestrictedAreaId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$door", camera.DoorControllerId ?? "");
            cmd.Parameters.AddWithValue("$cred", camera.SourceCredential ?? "");

            if (camera.Id > 0)
            {
                cmd.ExecuteNonQuery();
                return camera.Id;
            }
            else
            {
                return Convert.ToInt32(cmd.ExecuteScalar());
            }
        }
    }

    public void DeleteCamera(int id)
    {
        if (_connection == null) return;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "DELETE FROM Cameras WHERE Id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
    }

    private string ScrubMarkerPath => _dbFilePath + ".scrub-pending";

    /// <summary>
    /// SEC-1: VACUUM rebuilds every page from live rows only (and secure_delete
    /// zeroes what is freed), then the TRUNCATE checkpoint empties the WAL, so a
    /// replaced plain-text credential survives neither in free pages nor in old
    /// WAL frames. When another process keeps the WAL busy, a marker file beside
    /// the database makes the next start retry.
    /// </summary>
    public bool ScrubFreedPages()
    {
        if (_connection == null) return false;

        bool done;
        lock (_sync)
        {
            try
            {
                using (var cmd = _connection.CreateCommand())
                {
                    cmd.CommandText = "PRAGMA secure_delete = ON; PRAGMA wal_checkpoint(TRUNCATE); VACUUM;";
                    cmd.ExecuteNonQuery();
                }

                using var checkpoint = _connection.CreateCommand();
                checkpoint.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
                using var reader = checkpoint.ExecuteReader();
                done = reader.Read() && reader.GetInt32(0) == 0;
            }
            catch (SqliteException ex)
            {
                _logger.LogWarning(
                    "Free-page scrub could not finish (SQLite error {Code}); it is retried at the next start.",
                    ex.SqliteErrorCode);
                done = false;
            }
        }

        try
        {
            if (done && File.Exists(ScrubMarkerPath))
                File.Delete(ScrubMarkerPath);
            else if (!done)
                File.WriteAllText(ScrubMarkerPath, "SEC-1 free-page scrub pending; retried at the next start.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Could not update the free-page scrub marker: {Error}", ex.Message);
        }

        if (!done)
            _logger.LogWarning("Free-page scrub incomplete: the write-ahead log was busy. It is retried at the next start.");
        return done;
    }

    public IEnumerable<User> GetUsers()
    {
        var list = new List<User>();
        if (_connection == null) return list;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT Id, Username, PasswordHash, DisplayName, Role, IsActive, MustChangePassword, CreatedUtc, LastLoginUtc FROM Users;";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new User
                {
                    Id = reader.GetInt32(0),
                    Username = reader.GetString(1),
                    PasswordHash = reader.GetString(2),
                    DisplayName = reader.GetString(3),
                    Role = reader.GetString(4),
                    IsActive = reader.GetInt32(5) == 1,
                    MustChangePassword = reader.GetInt32(6) == 1,
                    CreatedUtc = DateTime.Parse(reader.GetString(7)),
                    LastLoginUtc = reader.IsDBNull(8) ? null : DateTime.Parse(reader.GetString(8))
                });
            }
        }
        return list;
    }

    public User? GetUserByUsername(string username)
    {
        if (_connection == null) return null;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT Id, Username, PasswordHash, DisplayName, Role, IsActive, MustChangePassword, CreatedUtc, LastLoginUtc FROM Users WHERE Username = $username;";
            cmd.Parameters.AddWithValue("$username", username);
            using var reader = cmd.ExecuteReader();
            if (reader.Read())
            {
                return new User
                {
                    Id = reader.GetInt32(0),
                    Username = reader.GetString(1),
                    PasswordHash = reader.GetString(2),
                    DisplayName = reader.GetString(3),
                    Role = reader.GetString(4),
                    IsActive = reader.GetInt32(5) == 1,
                    MustChangePassword = reader.GetInt32(6) == 1,
                    CreatedUtc = DateTime.Parse(reader.GetString(7)),
                    LastLoginUtc = reader.IsDBNull(8) ? null : DateTime.Parse(reader.GetString(8))
                };
            }
        }
        return null;
    }

    public int SaveUser(User user)
    {
        if (_connection == null) return 0;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            if (user.Id > 0)
            {
                cmd.CommandText = @"
                    UPDATE Users 
                    SET Username = $username, PasswordHash = $hash, DisplayName = $display, Role = $role, 
                        IsActive = $active, MustChangePassword = $must, LastLoginUtc = $last 
                    WHERE Id = $id;";
                cmd.Parameters.AddWithValue("$id", user.Id);
            }
            else
            {
                cmd.CommandText = @"
                    INSERT INTO Users (Username, PasswordHash, DisplayName, Role, IsActive, MustChangePassword, CreatedUtc, LastLoginUtc) 
                    VALUES ($username, $hash, $display, $role, $active, $must, $created, $last);
                    SELECT last_insert_rowid();";
            }
            cmd.Parameters.AddWithValue("$username", user.Username);
            cmd.Parameters.AddWithValue("$hash", user.PasswordHash);
            cmd.Parameters.AddWithValue("$display", user.DisplayName);
            cmd.Parameters.AddWithValue("$role", user.Role);
            cmd.Parameters.AddWithValue("$active", user.IsActive ? 1 : 0);
            cmd.Parameters.AddWithValue("$must", user.MustChangePassword ? 1 : 0);
            cmd.Parameters.AddWithValue("$created", user.CreatedUtc.ToString("o"));
            cmd.Parameters.AddWithValue("$last", user.LastLoginUtc.HasValue ? user.LastLoginUtc.Value.ToString("o") : DBNull.Value);

            if (user.Id > 0)
            {
                cmd.ExecuteNonQuery();
                return user.Id;
            }
            else
            {
                return Convert.ToInt32(cmd.ExecuteScalar());
            }
        }
    }

    public void DeleteUser(int id)
    {
        if (_connection == null) return;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "DELETE FROM Users WHERE Id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
    }

    public IEnumerable<string> GetUserCameras(int userId)
    {
        if (_connection == null) return Enumerable.Empty<string>();

        lock (_sync)
        {
            var names = new List<string>();
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT CameraName FROM UserCameras WHERE UserId = $uid;";
            cmd.Parameters.AddWithValue("$uid", userId);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                names.Add(reader.GetString(0));
            return names;
        }
    }

    public void SetUserCameras(int userId, IEnumerable<string> cameraNames)
    {
        if (_connection == null) return;

        lock (_sync)
        {
            using var transaction = _connection.BeginTransaction(deferred: false);

            using (var delete = _connection.CreateCommand())
            {
                delete.Transaction = transaction;
                delete.CommandText = "DELETE FROM UserCameras WHERE UserId = $uid;";
                delete.Parameters.AddWithValue("$uid", userId);
                delete.ExecuteNonQuery();
            }

            foreach (var name in cameraNames.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                using var insert = _connection.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText =
                    "INSERT OR IGNORE INTO UserCameras (UserId, CameraName) VALUES ($uid, $name);";
                insert.Parameters.AddWithValue("$uid", userId);
                insert.Parameters.AddWithValue("$name", name);
                insert.ExecuteNonQuery();
            }

            transaction.Commit();
        }
    }

    public IEnumerable<int> GetUserPersons(int userId)
    {
        if (_connection == null) return Enumerable.Empty<int>();

        lock (_sync)
        {
            var ids = new List<int>();
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT PersonId FROM UserPersons WHERE UserId = $uid;";
            cmd.Parameters.AddWithValue("$uid", userId);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                ids.Add(reader.GetInt32(0));
            return ids;
        }
    }

    public void SetUserPersons(int userId, IEnumerable<int> personIds)
    {
        if (_connection == null) return;

        lock (_sync)
        {
            using var transaction = _connection.BeginTransaction(deferred: false);

            using (var delete = _connection.CreateCommand())
            {
                delete.Transaction = transaction;
                delete.CommandText = "DELETE FROM UserPersons WHERE UserId = $uid;";
                delete.Parameters.AddWithValue("$uid", userId);
                delete.ExecuteNonQuery();
            }

            foreach (var personId in personIds.Distinct())
            {
                using var insert = _connection.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText =
                    "INSERT OR IGNORE INTO UserPersons (UserId, PersonId) VALUES ($uid, $pid);";
                insert.Parameters.AddWithValue("$uid", userId);
                insert.Parameters.AddWithValue("$pid", personId);
                insert.ExecuteNonQuery();
            }

            transaction.Commit();
        }
    }

    public void AddUserPerson(int userId, int personId)
    {
        if (_connection == null) return;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText =
                "INSERT OR IGNORE INTO UserPersons (UserId, PersonId) VALUES ($uid, $pid);";
            cmd.Parameters.AddWithValue("$uid", userId);
            cmd.Parameters.AddWithValue("$pid", personId);
            cmd.ExecuteNonQuery();
        }
    }

    public IReadOnlyList<EvidenceOwner> FindEvidenceOwners(string fileName)
    {
        var owners = new List<EvidenceOwner>();
        if (_connection == null || string.IsNullOrWhiteSpace(fileName)) return owners;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = @"
SELECT 'AccessLog', Id, CameraId, PersonId FROM AccessLogs WHERE SnapshotFile = $file
UNION ALL SELECT 'AccessLog', Id, CameraId, PersonId FROM AccessLogs WHERE ClipFile = $file
UNION ALL SELECT 'UnknownPerson', Id, CameraId, NULL FROM UnknownPersons WHERE BestSnapshotFile = $file
UNION ALL SELECT 'PlateEvent', Id, CameraId, NULL FROM PlateEvents WHERE CropFile = $file
UNION ALL SELECT 'PlateEvent', Id, CameraId, NULL FROM PlateEvents WHERE ClipFile = $file
LIMIT 50;";
            cmd.Parameters.AddWithValue("$file", fileName);

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                owners.Add(new EvidenceOwner(
                    reader.GetString(0),
                    reader.GetInt32(1),
                    reader.IsDBNull(2) ? "" : reader.GetString(2),
                    reader.IsDBNull(3) ? null : reader.GetInt32(3)));
            }
        }
        return owners;
    }

    public bool PersonSeenOnCameras(int personId, IReadOnlyCollection<string> cameraNames)
    {
        if (_connection == null || personId <= 0 || cameraNames == null) return false;

        var names = cameraNames
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(500)
            .ToList();
        if (names.Count == 0) return false;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            var placeholders = new List<string>(names.Count);
            for (int i = 0; i < names.Count; i++)
            {
                placeholders.Add("$cam" + i);
                cmd.Parameters.AddWithValue("$cam" + i, names[i]);
            }
            cmd.CommandText =
                "SELECT EXISTS (SELECT 1 FROM AccessLogs WHERE PersonId = $pid AND CameraId COLLATE NOCASE IN (" +
                string.Join(", ", placeholders) + "));";
            cmd.Parameters.AddWithValue("$pid", personId);
            return Convert.ToInt64(cmd.ExecuteScalar()) != 0;
        }
    }

    public int MarkEvidenceExpired(string storageArea, IReadOnlyCollection<string> fileNames, DateTime expiredUtc)
    {
        var statements = EvidenceExpiryStatements.For(storageArea);
        if (_connection == null || fileNames == null || statements.Length == 0) return 0;
        var names = EvidenceExpiryStatements.Names(fileNames);
        if (names.Count == 0) return 0;
        string stamp = (expiredUtc.Kind == DateTimeKind.Utc ? expiredUtc : expiredUtc.ToUniversalTime()).ToString("o");

        lock (_sync)
        {
            using var tx = _connection.BeginTransaction(deferred: false);
            int changed = 0;
            foreach (var chunk in names.Chunk(EvidenceExpiryStatements.ChunkSize))
            {
                foreach (var statement in statements)
                {
                    using var cmd = _connection.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = statement.Replace("{files}", EvidenceExpiryStatements.Placeholders(chunk.Length));
                    for (int i = 0; i < chunk.Length; i++)
                        cmd.Parameters.AddWithValue("@f" + i, chunk[i]);
                    cmd.Parameters.AddWithValue("@expired", stamp);
                    changed += cmd.ExecuteNonQuery();
                }
            }
            tx.Commit();
            return changed;
        }
    }

    // --- Audit Trail API ---

    // --- Alert rules + notification history ---

    public IEnumerable<AlertRule> GetAlertRules()
    {
        var list = new List<AlertRule>();
        if (_connection == null) return list;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = @"
SELECT Id, RuleKey, DisplayName, Enabled, Recipients, CooldownMinutes, ThresholdMinutes
FROM AlertRules ORDER BY Id;";

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new AlertRule
                {
                    Id = reader.GetInt32(0),
                    RuleKey = reader.GetString(1),
                    DisplayName = reader.GetString(2),
                    Enabled = reader.GetInt32(3) != 0,
                    Recipients = reader.GetString(4),
                    CooldownMinutes = reader.GetInt32(5),
                    ThresholdMinutes = reader.GetInt32(6)
                });
            }
        }
        return list;
    }

    public int SaveAlertRule(AlertRule rule)
    {
        if (_connection == null) return -1;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            if (rule.Id <= 0)
            {
                cmd.CommandText = @"
INSERT INTO AlertRules (RuleKey, DisplayName, Enabled, Recipients, CooldownMinutes, ThresholdMinutes)
VALUES ($key, $name, $enabled, $rcpt, $cool, $thresh);
SELECT last_insert_rowid();";
            }
            else
            {
                cmd.CommandText = @"
UPDATE AlertRules SET
    RuleKey = $key, DisplayName = $name, Enabled = $enabled,
    Recipients = $rcpt, CooldownMinutes = $cool, ThresholdMinutes = $thresh
WHERE Id = $id;
SELECT $id;";
                cmd.Parameters.AddWithValue("$id", rule.Id);
            }

            cmd.Parameters.AddWithValue("$key", rule.RuleKey);
            cmd.Parameters.AddWithValue("$name", rule.DisplayName);
            cmd.Parameters.AddWithValue("$enabled", rule.Enabled ? 1 : 0);
            cmd.Parameters.AddWithValue("$rcpt", rule.Recipients);
            cmd.Parameters.AddWithValue("$cool", rule.CooldownMinutes);
            cmd.Parameters.AddWithValue("$thresh", rule.ThresholdMinutes);

            return Convert.ToInt32(cmd.ExecuteScalar());
        }
    }

    public IEnumerable<NotificationRecord> GetRecentNotifications(int limit)
    {
        var list = new List<NotificationRecord>();
        if (_connection == null) return list;
        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = @"SELECT Id, TimestampUtc, RuleKey, Subject, Channel, Status, Error, Recipients, Body, AttemptCount, NextAttemptUtc, IdempotencyKey, LeaseOwner, LeaseExpiresUtc, LastAttemptUtc, FailureKind, CompletedUtc FROM NotificationLog ORDER BY Id DESC LIMIT $limit;";
            cmd.Parameters.AddWithValue("$limit", limit);
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) list.Add(ReadNotification(reader));
        }
        return list;
    }

    public IEnumerable<NotificationRecord> GetPendingNotifications(DateTime dueUtc, int limit)
    {
        var list = new List<NotificationRecord>();
        if (_connection == null) return list;
        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = @"SELECT Id, TimestampUtc, RuleKey, Subject, Channel, Status, Error, Recipients, Body, AttemptCount, NextAttemptUtc, IdempotencyKey, LeaseOwner, LeaseExpiresUtc, LastAttemptUtc, FailureKind, CompletedUtc
FROM NotificationLog
WHERE Status = 'Pending' AND (NextAttemptUtc IS NULL OR NextAttemptUtc <= $due)
ORDER BY Id LIMIT $limit;";
            cmd.Parameters.AddWithValue("$due", dueUtc.ToString("o"));
            cmd.Parameters.AddWithValue("$limit", limit);
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) list.Add(ReadNotification(reader));
        }
        return list;
    }

    private static NotificationRecord ReadNotification(SqliteDataReader reader) => new()
    {
        Id = reader.GetInt32(0),
        TimestampUtc = DateTime.Parse(reader.GetString(1)),
        RuleKey = reader.GetString(2),
        Subject = reader.GetString(3),
        Channel = reader.GetString(4),
        Status = reader.GetString(5),
        Error = reader.IsDBNull(6) ? null : reader.GetString(6),
        Recipients = reader.IsDBNull(7) ? "" : reader.GetString(7),
        Body = reader.IsDBNull(8) ? "" : reader.GetString(8),
        AttemptCount = reader.IsDBNull(9) ? 0 : reader.GetInt32(9),
        NextAttemptUtc = reader.IsDBNull(10) ? null : DateTime.Parse(reader.GetString(10)),
        IdempotencyKey = reader.IsDBNull(11) ? "" : reader.GetString(11),
        LeaseOwner = reader.IsDBNull(12) ? null : reader.GetString(12),
        LeaseExpiresUtc = reader.IsDBNull(13) ? null : DateTime.Parse(reader.GetString(13)),
        LastAttemptUtc = reader.IsDBNull(14) ? null : DateTime.Parse(reader.GetString(14)),
        FailureKind = reader.IsDBNull(15) ? null : reader.GetString(15),
        CompletedUtc = reader.IsDBNull(16) ? null : DateTime.Parse(reader.GetString(16))
    };

    public int SaveNotification(NotificationRecord record)
    {
        if (_connection == null) return -1;
        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            ConfigureNotificationInsert(cmd, record);
            return Convert.ToInt32(cmd.ExecuteScalar());
        }
    }

    public bool UpdateNotificationStatus(NotificationRecord record)
    {
        if (_connection == null) return false;
        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = @"UPDATE NotificationLog SET
Status=$status, Error=$error, AttemptCount=$attempts, NextAttemptUtc=$next,
IdempotencyKey=$idem, LeaseOwner=$owner, LeaseExpiresUtc=$lease,
LastAttemptUtc=$last, FailureKind=$failure, CompletedUtc=$completed
WHERE Id=$id;";
            AddNotificationStateParameters(cmd, record);
            cmd.Parameters.AddWithValue("$id", record.Id);
            return cmd.ExecuteNonQuery() > 0;
        }
    }

    public NotificationEnqueueResult EnqueueNotification(NotificationRecord record, DateTime dedupeSinceUtc)
    {
        if (_connection == null) return new NotificationEnqueueResult(-1, false);
        lock (_sync)
        {
            using var tx = _connection.BeginTransaction(deferred: false);
            try
            {
                using (var existing = _connection.CreateCommand())
                {
                    existing.Transaction = tx;
                    existing.CommandText = @"SELECT Id FROM NotificationLog
WHERE IdempotencyKey=$idem AND
      (Status IN ('Pending','Processing') OR TimestampUtc >= $since)
ORDER BY Id DESC LIMIT 1;";
                    existing.Parameters.AddWithValue("$idem", record.IdempotencyKey ?? "");
                    existing.Parameters.AddWithValue("$since", dedupeSinceUtc.ToString("o"));
                    object? id = existing.ExecuteScalar();
                    if (id != null && id != DBNull.Value)
                    {
                        tx.Commit();
                        return new NotificationEnqueueResult(Convert.ToInt32(id), false);
                    }
                }

                using var insert = _connection.CreateCommand();
                insert.Transaction = tx;
                ConfigureNotificationInsert(insert, record);
                int createdId = Convert.ToInt32(insert.ExecuteScalar());
                tx.Commit();
                return new NotificationEnqueueResult(createdId, true);
            }
            catch
            {
                tx.Rollback();
                throw;
            }
        }
    }

    public NotificationRecord? TryClaimNotification(
        int id, string leaseOwner, DateTime nowUtc, DateTime leaseExpiresUtc)
    {
        return ClaimNotifications(nowUtc, 1, leaseOwner, leaseExpiresUtc, id).FirstOrDefault();
    }

    public IEnumerable<NotificationRecord> ClaimPendingNotifications(
        DateTime nowUtc, int limit, string leaseOwner, DateTime leaseExpiresUtc)
    {
        return ClaimNotifications(nowUtc, limit, leaseOwner, leaseExpiresUtc, null);
    }

    private List<NotificationRecord> ClaimNotifications(
        DateTime nowUtc, int limit, string leaseOwner, DateTime leaseExpiresUtc, int? onlyId)
    {
        var result = new List<NotificationRecord>();
        if (_connection == null || limit <= 0) return result;
        lock (_sync)
        {
            using var tx = _connection.BeginTransaction(deferred: false);
            try
            {
                var candidates = new List<(int Id, bool Recovered)>();
                using (var select = _connection.CreateCommand())
                {
                    select.Transaction = tx;
                    select.CommandText = @"SELECT Id, Status FROM NotificationLog
WHERE ($id IS NULL OR Id=$id) AND (
    (Status='Pending' AND (NextAttemptUtc IS NULL OR NextAttemptUtc <= $now)) OR
    (Status='Processing' AND LeaseExpiresUtc IS NOT NULL AND LeaseExpiresUtc <= $now))
ORDER BY Id LIMIT $limit;";
                    select.Parameters.AddWithValue("$id", (object?)onlyId ?? DBNull.Value);
                    select.Parameters.AddWithValue("$now", nowUtc.ToString("o"));
                    select.Parameters.AddWithValue("$limit", limit);
                    using var reader = select.ExecuteReader();
                    while (reader.Read())
                        candidates.Add((reader.GetInt32(0),
                            string.Equals(reader.GetString(1), "Processing", StringComparison.OrdinalIgnoreCase)));
                }

                foreach (var candidate in candidates)
                {
                    using var update = _connection.CreateCommand();
                    update.Transaction = tx;
                    update.CommandText = @"UPDATE NotificationLog SET
Status='Processing', LeaseOwner=$owner, LeaseExpiresUtc=$lease,
LastAttemptUtc=$now, NextAttemptUtc=NULL, AttemptCount=AttemptCount+1
WHERE Id=$id AND (
    (Status='Pending' AND (NextAttemptUtc IS NULL OR NextAttemptUtc <= $now)) OR
    (Status='Processing' AND LeaseExpiresUtc IS NOT NULL AND LeaseExpiresUtc <= $now));";
                    update.Parameters.AddWithValue("$owner", leaseOwner);
                    update.Parameters.AddWithValue("$lease", leaseExpiresUtc.ToString("o"));
                    update.Parameters.AddWithValue("$now", nowUtc.ToString("o"));
                    update.Parameters.AddWithValue("$id", candidate.Id);
                    if (update.ExecuteNonQuery() == 0) continue;

                    using var read = _connection.CreateCommand();
                    read.Transaction = tx;
                    read.CommandText = @"SELECT Id, TimestampUtc, RuleKey, Subject, Channel, Status, Error, Recipients, Body, AttemptCount, NextAttemptUtc, IdempotencyKey, LeaseOwner, LeaseExpiresUtc, LastAttemptUtc, FailureKind, CompletedUtc FROM NotificationLog WHERE Id=$id;";
                    read.Parameters.AddWithValue("$id", candidate.Id);
                    using var claimedReader = read.ExecuteReader();
                    if (claimedReader.Read())
                    {
                        var row = ReadNotification(claimedReader);
                        row.LeaseRecovered = candidate.Recovered;
                        result.Add(row);
                    }
                }

                tx.Commit();
                return result;
            }
            catch
            {
                tx.Rollback();
                throw;
            }
        }
    }

    public bool CompleteNotificationAttempt(
        NotificationRecord record, string leaseOwner, NotificationDeliveryAttempt attempt)
    {
        if (_connection == null) return false;
        lock (_sync)
        {
            using var tx = _connection.BeginTransaction(deferred: false);
            try
            {
                using var update = _connection.CreateCommand();
                update.Transaction = tx;
                update.CommandText = @"UPDATE NotificationLog SET
Status=$status, Error=$error, AttemptCount=$attempts, NextAttemptUtc=$next,
IdempotencyKey=$idem, LeaseOwner=NULL, LeaseExpiresUtc=NULL,
LastAttemptUtc=$last, FailureKind=$failure, CompletedUtc=$completed
WHERE Id=$id AND Status='Processing' AND LeaseOwner=$leaseOwner;";
                AddNotificationStateParameters(update, record);
                update.Parameters.AddWithValue("$id", record.Id);
                update.Parameters.AddWithValue("$leaseOwner", leaseOwner);
                if (update.ExecuteNonQuery() == 0)
                {
                    tx.Rollback();
                    return false;
                }

                using var audit = _connection.CreateCommand();
                audit.Transaction = tx;
                audit.CommandText = @"INSERT INTO NotificationDeliveryAttempts
(NotificationId, AttemptNumber, StartedUtc, CompletedUtc, WorkerId, Outcome, FailureKind, Error, LeaseRecovered)
VALUES ($notification, $attempt, $started, $completed, $worker, $outcome, $failure, $error, $recovered);";
                audit.Parameters.AddWithValue("$notification", attempt.NotificationId);
                audit.Parameters.AddWithValue("$attempt", attempt.AttemptNumber);
                audit.Parameters.AddWithValue("$started", attempt.StartedUtc.ToString("o"));
                audit.Parameters.AddWithValue("$completed", attempt.CompletedUtc.ToString("o"));
                audit.Parameters.AddWithValue("$worker", attempt.WorkerId);
                audit.Parameters.AddWithValue("$outcome", attempt.Outcome);
                audit.Parameters.AddWithValue("$failure", (object?)attempt.FailureKind ?? DBNull.Value);
                audit.Parameters.AddWithValue("$error", (object?)attempt.Error ?? DBNull.Value);
                audit.Parameters.AddWithValue("$recovered", attempt.LeaseRecovered ? 1 : 0);
                audit.ExecuteNonQuery();
                tx.Commit();
                return true;
            }
            catch
            {
                tx.Rollback();
                throw;
            }
        }
    }

    public IEnumerable<NotificationDeliveryAttempt> GetNotificationAttempts(int notificationId, int limit)
    {
        var list = new List<NotificationDeliveryAttempt>();
        if (_connection == null) return list;
        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = @"SELECT Id, NotificationId, AttemptNumber, StartedUtc, CompletedUtc,
WorkerId, Outcome, FailureKind, Error, LeaseRecovered
FROM NotificationDeliveryAttempts WHERE NotificationId=$id ORDER BY Id DESC LIMIT $limit;";
            cmd.Parameters.AddWithValue("$id", notificationId);
            cmd.Parameters.AddWithValue("$limit", limit);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new NotificationDeliveryAttempt
                {
                    Id = reader.GetInt32(0),
                    NotificationId = reader.GetInt32(1),
                    AttemptNumber = reader.GetInt32(2),
                    StartedUtc = DateTime.Parse(reader.GetString(3)),
                    CompletedUtc = DateTime.Parse(reader.GetString(4)),
                    WorkerId = reader.GetString(5),
                    Outcome = reader.GetString(6),
                    FailureKind = reader.IsDBNull(7) ? null : reader.GetString(7),
                    Error = reader.IsDBNull(8) ? null : reader.GetString(8),
                    LeaseRecovered = reader.GetInt32(9) != 0
                });
            }
        }
        return list;
    }

    private static void ConfigureNotificationInsert(SqliteCommand cmd, NotificationRecord record)
    {
        cmd.CommandText = @"INSERT INTO NotificationLog
(TimestampUtc, RuleKey, Subject, Channel, Status, Error, Recipients, Body,
 AttemptCount, NextAttemptUtc, IdempotencyKey, LeaseOwner, LeaseExpiresUtc,
 LastAttemptUtc, FailureKind, CompletedUtc)
VALUES ($ts,$key,$subject,$channel,$status,$error,$recipients,$body,
 $attempts,$next,$idem,$owner,$lease,$last,$failure,$completed);
SELECT last_insert_rowid();";
        cmd.Parameters.AddWithValue("$ts", record.TimestampUtc.ToString("o"));
        cmd.Parameters.AddWithValue("$key", record.RuleKey);
        cmd.Parameters.AddWithValue("$subject", record.Subject);
        cmd.Parameters.AddWithValue("$channel", record.Channel);
        AddNotificationStateParameters(cmd, record);
        cmd.Parameters.AddWithValue("$recipients", record.Recipients ?? "");
        cmd.Parameters.AddWithValue("$body", record.Body ?? "");
    }

    private static void AddNotificationStateParameters(SqliteCommand cmd, NotificationRecord record)
    {
        cmd.Parameters.AddWithValue("$status", record.Status);
        cmd.Parameters.AddWithValue("$error", (object?)record.Error ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$attempts", record.AttemptCount);
        cmd.Parameters.AddWithValue("$next", (object?)record.NextAttemptUtc?.ToString("o") ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$idem", record.IdempotencyKey ?? "");
        cmd.Parameters.AddWithValue("$owner", (object?)record.LeaseOwner ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$lease", (object?)record.LeaseExpiresUtc?.ToString("o") ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$last", (object?)record.LastAttemptUtc?.ToString("o") ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$failure", (object?)record.FailureKind ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$completed", (object?)record.CompletedUtc?.ToString("o") ?? DBNull.Value);
    }

    public IEnumerable<Credential> GetCredentials()
    {
        var list = new List<Credential>();
        if (_connection == null) return list;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT Id, CredentialId, Type, PersonId, Status, ValidFrom, ValidTo, Notes, CreatedUtc FROM Credentials ORDER BY CredentialId;";

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(ReadCredential(reader));
            }
        }
        return list;
    }

    public Credential? GetCredentialByCredentialId(string credentialId)
    {
        if (_connection == null || string.IsNullOrWhiteSpace(credentialId)) return null;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT Id, CredentialId, Type, PersonId, Status, ValidFrom, ValidTo, Notes, CreatedUtc FROM Credentials WHERE CredentialId = $cid COLLATE NOCASE LIMIT 1;";
            cmd.Parameters.AddWithValue("$cid", credentialId.Trim());

            using var reader = cmd.ExecuteReader();
            return reader.Read() ? ReadCredential(reader) : null;
        }
    }

    private static Credential ReadCredential(Microsoft.Data.Sqlite.SqliteDataReader reader) => new()
    {
        Id = reader.GetInt32(0),
        CredentialId = reader.GetString(1),
        Type = reader.GetString(2),
        PersonId = reader.IsDBNull(3) ? null : reader.GetInt32(3),
        Status = reader.GetString(4),
        ValidFrom = DateTime.Parse(reader.GetString(5)),
        ValidTo = DateTime.Parse(reader.GetString(6)),
        Notes = reader.GetString(7),
        CreatedUtc = DateTime.Parse(reader.GetString(8))
    };

    public int SaveCredential(Credential credential)
    {
        if (_connection == null) return -1;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            if (credential.Id <= 0)
            {
                cmd.CommandText = @"
INSERT INTO Credentials (CredentialId, Type, PersonId, Status, ValidFrom, ValidTo, Notes, CreatedUtc)
VALUES ($cid, $type, $pid, $status, $from, $to, $notes, $created);
SELECT last_insert_rowid();";
                cmd.Parameters.AddWithValue("$created", credential.CreatedUtc.ToString("o"));
            }
            else
            {
                cmd.CommandText = @"
UPDATE Credentials SET
    CredentialId = $cid, Type = $type, PersonId = $pid,
    Status = $status, ValidFrom = $from, ValidTo = $to, Notes = $notes
WHERE Id = $id;
SELECT $id;";
                cmd.Parameters.AddWithValue("$id", credential.Id);
            }

            cmd.Parameters.AddWithValue("$cid", credential.CredentialId);
            cmd.Parameters.AddWithValue("$type", credential.Type);
            cmd.Parameters.AddWithValue("$pid", (object?)credential.PersonId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$status", credential.Status);
            cmd.Parameters.AddWithValue("$from", credential.ValidFrom.ToString("o"));
            cmd.Parameters.AddWithValue("$to", credential.ValidTo.ToString("o"));
            cmd.Parameters.AddWithValue("$notes", credential.Notes ?? "");

            return Convert.ToInt32(cmd.ExecuteScalar());
        }
    }

    public void DeleteCredential(int id)
    {
        if (_connection == null) return;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "DELETE FROM Credentials WHERE Id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
    }

    public IEnumerable<UnknownPerson> GetUnknownPersons()
    {
        var list = new List<UnknownPerson>();
        if (_connection == null) return list;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            // Working set, not an archive: newest 1000 review records.
            cmd.CommandText = "SELECT Id, FirstSeenUtc, LastSeenUtc, SeenCount, BestSnapshotFile, CameraId, Status, Note, ReviewedBy, ReviewedUtc, EnrolledPersonId, EvidenceExpiredUtc FROM UnknownPersons ORDER BY Id DESC LIMIT 1000;";

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                list.Add(ReadUnknownPerson(reader));
        }
        return list;
    }

    public UnknownPerson? GetUnknownPersonById(int id)
    {
        if (_connection == null) return null;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT Id, FirstSeenUtc, LastSeenUtc, SeenCount, BestSnapshotFile, CameraId, Status, Note, ReviewedBy, ReviewedUtc, EnrolledPersonId, EvidenceExpiredUtc FROM UnknownPersons WHERE Id = $id;";
            cmd.Parameters.AddWithValue("$id", id);

            using var reader = cmd.ExecuteReader();
            return reader.Read() ? ReadUnknownPerson(reader) : null;
        }
    }

    private static UnknownPerson ReadUnknownPerson(Microsoft.Data.Sqlite.SqliteDataReader reader) => new()
    {
        Id = reader.GetInt32(0),
        FirstSeenUtc = DateTime.Parse(reader.GetString(1)),
        LastSeenUtc = DateTime.Parse(reader.GetString(2)),
        SeenCount = reader.GetInt32(3),
        BestSnapshotFile = reader.GetString(4),
        CameraId = reader.GetString(5),
        Status = reader.GetString(6),
        Note = reader.GetString(7),
        ReviewedBy = reader.IsDBNull(8) ? null : reader.GetString(8),
        ReviewedUtc = reader.IsDBNull(9) ? null : DateTime.Parse(reader.GetString(9)),
        EnrolledPersonId = reader.IsDBNull(10) ? null : reader.GetInt32(10),
        EvidenceExpiredUtc = ReadOptionalUtc(reader, 11)
    };

    public int SaveUnknownPerson(UnknownPerson unknownPerson)
    {
        if (_connection == null) return -1;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            if (unknownPerson.Id <= 0)
            {
                cmd.CommandText = @"
INSERT INTO UnknownPersons (FirstSeenUtc, LastSeenUtc, SeenCount, BestSnapshotFile, CameraId, Status, Note, ReviewedBy, ReviewedUtc, EnrolledPersonId)
VALUES ($first, $last, $count, $snap, $camera, $status, $note, $by, $reviewed, $personId);
SELECT last_insert_rowid();";
            }
            else
            {
                cmd.CommandText = @"
UPDATE UnknownPersons SET
    FirstSeenUtc = $first, LastSeenUtc = $last, SeenCount = $count,
    BestSnapshotFile = $snap, CameraId = $camera, Status = $status,
    Note = $note, ReviewedBy = $by, ReviewedUtc = $reviewed,
    EnrolledPersonId = $personId
WHERE Id = $id;
SELECT $id;";
                cmd.Parameters.AddWithValue("$id", unknownPerson.Id);
            }

            cmd.Parameters.AddWithValue("$first", unknownPerson.FirstSeenUtc.ToString("o"));
            cmd.Parameters.AddWithValue("$last", unknownPerson.LastSeenUtc.ToString("o"));
            cmd.Parameters.AddWithValue("$count", unknownPerson.SeenCount);
            cmd.Parameters.AddWithValue("$snap", unknownPerson.BestSnapshotFile ?? "");
            cmd.Parameters.AddWithValue("$camera", unknownPerson.CameraId ?? "");
            cmd.Parameters.AddWithValue("$status", unknownPerson.Status);
            cmd.Parameters.AddWithValue("$note", unknownPerson.Note ?? "");
            cmd.Parameters.AddWithValue("$by", (object?)unknownPerson.ReviewedBy ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$reviewed", (object?)unknownPerson.ReviewedUtc?.ToString("o") ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$personId", (object?)unknownPerson.EnrolledPersonId ?? DBNull.Value);

            return Convert.ToInt32(cmd.ExecuteScalar());
        }
    }

    public IEnumerable<PlateWatchEntry> GetPlateWatchEntries()
    {
        var list = new List<PlateWatchEntry>();
        if (_connection == null) return list;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT Id, Plate, PlateKey, Category, Notes, CreatedBy, CreatedUtc FROM PlateWatchlist ORDER BY Id;";

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new PlateWatchEntry
                {
                    Id = reader.GetInt32(0),
                    Plate = reader.GetString(1),
                    PlateKey = reader.GetString(2),
                    Category = reader.GetString(3),
                    Notes = reader.IsDBNull(4) ? null : reader.GetString(4),
                    CreatedBy = reader.GetString(5),
                    CreatedUtc = DateTime.Parse(reader.GetString(6))
                });
            }
        }
        return list;
    }

    public int SavePlateWatchEntry(PlateWatchEntry entry)
    {
        if (_connection == null) return -1;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            if (entry.Id <= 0)
            {
                cmd.CommandText = @"
INSERT INTO PlateWatchlist (Plate, PlateKey, Category, Notes, CreatedBy, CreatedUtc)
VALUES ($plate, $key, $category, $notes, $by, $created);
SELECT last_insert_rowid();";
            }
            else
            {
                cmd.CommandText = @"
UPDATE PlateWatchlist SET
    Plate = $plate, PlateKey = $key, Category = $category,
    Notes = $notes, CreatedBy = $by, CreatedUtc = $created
WHERE Id = $id;
SELECT $id;";
                cmd.Parameters.AddWithValue("$id", entry.Id);
            }

            cmd.Parameters.AddWithValue("$plate", entry.Plate ?? "");
            cmd.Parameters.AddWithValue("$key", entry.PlateKey ?? "");
            cmd.Parameters.AddWithValue("$category", entry.Category ?? "Blacklist");
            cmd.Parameters.AddWithValue("$notes", (object?)entry.Notes ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$by", entry.CreatedBy ?? "");
            cmd.Parameters.AddWithValue("$created", entry.CreatedUtc.ToString("o"));

            return Convert.ToInt32(cmd.ExecuteScalar());
        }
    }

    public bool DeletePlateWatchEntry(int id)
    {
        if (_connection == null) return false;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "DELETE FROM PlateWatchlist WHERE Id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            return cmd.ExecuteNonQuery() > 0;
        }
    }

    private const string RegisteredVehicleSelectColumns = @"
Id, Plate, PlateKey, OwnershipType, OwnerPersonId, Department,
VehicleType, MakeModel, Color, RegistrationNumber,
ValidFromUtc, ValidUntilUtc, Status, SecurityCategory,
AllowedGates, Notes, CreatedBy, CreatedUtc, UpdatedBy, UpdatedUtc";

    public IEnumerable<RegisteredVehicle> GetRegisteredVehicles()
    {
        var list = new List<RegisteredVehicle>();
        if (_connection == null) return list;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = $@"
SELECT {RegisteredVehicleSelectColumns}
FROM RegisteredVehicles
ORDER BY PlateKey;";

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                list.Add(ReadRegisteredVehicle(reader));
        }

        return list;
    }

    public RegisteredVehicle? GetRegisteredVehicleById(int id)
    {
        if (_connection == null || id <= 0) return null;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = $@"
SELECT {RegisteredVehicleSelectColumns}
FROM RegisteredVehicles
WHERE Id = $id;";
            cmd.Parameters.AddWithValue("$id", id);

            using var reader = cmd.ExecuteReader();
            return reader.Read() ? ReadRegisteredVehicle(reader) : null;
        }
    }

    public RegisteredVehicle? GetRegisteredVehicleByPlateKey(string plateKey)
    {
        if (_connection == null || string.IsNullOrWhiteSpace(plateKey))
            return null;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = $@"
SELECT {RegisteredVehicleSelectColumns}
FROM RegisteredVehicles
WHERE PlateKey = $key;";
            cmd.Parameters.AddWithValue("$key", plateKey);

            using var reader = cmd.ExecuteReader();
            return reader.Read() ? ReadRegisteredVehicle(reader) : null;
        }
    }

    public int SaveRegisteredVehicle(RegisteredVehicle vehicle)
    {
        if (_connection == null) return -1;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();

            if (vehicle.Id <= 0)
            {
                cmd.CommandText = @"
INSERT INTO RegisteredVehicles (
    Plate, PlateKey, OwnershipType, OwnerPersonId, Department,
    VehicleType, MakeModel, Color, RegistrationNumber,
    ValidFromUtc, ValidUntilUtc, Status, SecurityCategory,
    AllowedGates, Notes, CreatedBy, CreatedUtc, UpdatedBy, UpdatedUtc)
VALUES (
    $plate, $key, $ownership, $owner, $department,
    $type, $make, $color, $registration,
    $validFrom, $validUntil, $status, $security,
    $gates, $notes, $createdBy, $created, $updatedBy, $updated);
SELECT last_insert_rowid();";
            }
            else
            {
                cmd.CommandText = @"
UPDATE RegisteredVehicles SET
    Plate = $plate,
    PlateKey = $key,
    OwnershipType = $ownership,
    OwnerPersonId = $owner,
    Department = $department,
    VehicleType = $type,
    MakeModel = $make,
    Color = $color,
    RegistrationNumber = $registration,
    ValidFromUtc = $validFrom,
    ValidUntilUtc = $validUntil,
    Status = $status,
    SecurityCategory = $security,
    AllowedGates = $gates,
    Notes = $notes,
    UpdatedBy = $updatedBy,
    UpdatedUtc = $updated
WHERE Id = $id;
SELECT $id;";
                cmd.Parameters.AddWithValue("$id", vehicle.Id);
            }

            cmd.Parameters.AddWithValue("$plate", vehicle.Plate ?? "");
            cmd.Parameters.AddWithValue("$key", vehicle.PlateKey ?? "");
            cmd.Parameters.AddWithValue("$ownership", vehicle.OwnershipType ?? "University");
            cmd.Parameters.AddWithValue("$owner", (object?)vehicle.OwnerPersonId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$department", vehicle.Department ?? "");
            cmd.Parameters.AddWithValue("$type", vehicle.VehicleType ?? "Car");
            cmd.Parameters.AddWithValue("$make", vehicle.MakeModel ?? "");
            cmd.Parameters.AddWithValue("$color", vehicle.Color ?? "");
            cmd.Parameters.AddWithValue("$registration", vehicle.RegistrationNumber ?? "");
            cmd.Parameters.AddWithValue("$validFrom", vehicle.ValidFromUtc.ToString("o"));
            cmd.Parameters.AddWithValue("$validUntil", vehicle.ValidUntilUtc.ToString("o"));
            cmd.Parameters.AddWithValue("$status", vehicle.Status ?? "Active");
            cmd.Parameters.AddWithValue("$security", vehicle.SecurityCategory ?? "Normal");
            cmd.Parameters.AddWithValue("$gates", vehicle.AllowedGates ?? "");
            cmd.Parameters.AddWithValue("$notes", vehicle.Notes ?? "");

            if (vehicle.Id <= 0)
            {
                cmd.Parameters.AddWithValue("$createdBy", vehicle.CreatedBy ?? "");
                cmd.Parameters.AddWithValue("$created", vehicle.CreatedUtc.ToString("o"));
            }

            cmd.Parameters.AddWithValue("$updatedBy", vehicle.UpdatedBy ?? "");
            cmd.Parameters.AddWithValue("$updated", vehicle.UpdatedUtc.ToString("o"));

            return Convert.ToInt32(cmd.ExecuteScalar());
        }
    }

    private static RegisteredVehicle ReadRegisteredVehicle(
        Microsoft.Data.Sqlite.SqliteDataReader reader) =>
        new()
        {
            Id = reader.GetInt32(0),
            Plate = reader.GetString(1),
            PlateKey = reader.GetString(2),
            OwnershipType = reader.GetString(3),
            OwnerPersonId = reader.IsDBNull(4) ? null : reader.GetInt32(4),
            Department = reader.GetString(5),
            VehicleType = reader.GetString(6),
            MakeModel = reader.GetString(7),
            Color = reader.GetString(8),
            RegistrationNumber = reader.GetString(9),
            ValidFromUtc = DateTime.Parse(reader.GetString(10)),
            ValidUntilUtc = DateTime.Parse(reader.GetString(11)),
            Status = reader.GetString(12),
            SecurityCategory = reader.GetString(13),
            AllowedGates = reader.GetString(14),
            Notes = reader.GetString(15),
            CreatedBy = reader.GetString(16),
            CreatedUtc = DateTime.Parse(reader.GetString(17)),
            UpdatedBy = reader.GetString(18),
            UpdatedUtc = DateTime.Parse(reader.GetString(19))
        };

    private const string VisitorSelectColumns = @"
Id, PassId, PassCode, PassType, PassStatus, ApprovalStatus,
Name, Cnic, Phone, Organization, Purpose,
HostPersonId, HostRegistrationNo, HostName, HostDepartment,
Destination, AllowedArea, Gate, Status, ValidHours,
ExpectedAtUtc, ValidFromUtc, CheckInUtc, CheckOutUtc, ValidUntilUtc,
ApprovedBy, ApprovedUtc, RejectedBy, RejectedUtc, RevokedBy, RevokedUtc,
DecisionNote, Version, CreatedUtc";

    public IEnumerable<Visitor> GetVisitors()
    {
        var list = new List<Visitor>();
        if (_connection == null) return list;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = $"SELECT {VisitorSelectColumns} FROM Visitors ORDER BY Id DESC;";
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) list.Add(ReadVisitor(reader));
        }
        return list;
    }

    public Visitor? GetVisitorById(int id)
    {
        if (_connection == null || id <= 0) return null;
        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = $"SELECT {VisitorSelectColumns} FROM Visitors WHERE Id = $id LIMIT 1;";
            cmd.Parameters.AddWithValue("$id", id);
            using var reader = cmd.ExecuteReader();
            return reader.Read() ? ReadVisitor(reader) : null;
        }
    }

    public Visitor? GetVisitorByPassCode(string passCode)
    {
        if (_connection == null || string.IsNullOrWhiteSpace(passCode)) return null;
        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = $"SELECT {VisitorSelectColumns} FROM Visitors WHERE UPPER(PassCode) = UPPER($code) LIMIT 1;";
            cmd.Parameters.AddWithValue("$code", passCode.Trim());
            using var reader = cmd.ExecuteReader();
            return reader.Read() ? ReadVisitor(reader) : null;
        }
    }

    public int SaveVisitor(Visitor visitor)
    {
        if (_connection == null) return -1;

        lock (_sync)
        {
            using var tx = _connection.BeginTransaction();
            try
            {
                // One non-terminal request per identity document. SQLite's
                // write transaction and process lock make this check+insert atomic.
                if (visitor.Id <= 0)
                {
                    using var duplicate = _connection.CreateCommand();
                    duplicate.Transaction = tx;
                    duplicate.CommandText = @"
SELECT Id FROM Visitors
WHERE UPPER(TRIM(Cnic)) = UPPER(TRIM($cnic))
  AND Status NOT IN ('Checked Out','Rejected','Cancelled')
LIMIT 1;";
                    duplicate.Parameters.AddWithValue("$cnic", visitor.Cnic);
                    if (duplicate.ExecuteScalar() != null) return -1;
                }

                using var cmd = _connection.CreateCommand();
                cmd.Transaction = tx;
                if (visitor.Id <= 0)
                {
                    cmd.CommandText = @"
INSERT INTO Visitors (
    PassId, PassCode, PassType, PassStatus, ApprovalStatus,
    Name, Cnic, Phone, Organization, Purpose,
    HostPersonId, HostRegistrationNo, HostName, HostDepartment,
    Destination, AllowedArea, Gate, Status, ValidHours,
    ExpectedAtUtc, ValidFromUtc, CheckInUtc, CheckOutUtc, ValidUntilUtc,
    ApprovedBy, ApprovedUtc, RejectedBy, RejectedUtc, RevokedBy, RevokedUtc,
    DecisionNote, Version, CreatedUtc)
VALUES (
    $pass, $passCode, $passType, $passStatus, $approval,
    $name, $cnic, $phone, $org, $purpose,
    $hostPersonId, $hostReg, $host, $hostDept,
    $dest, $area, $gate, $status, $hours,
    $expected, $validFrom, $checkin, $checkout, $validUntil,
    $approvedBy, $approvedUtc, $rejectedBy, $rejectedUtc, $revokedBy, $revokedUtc,
    $note, 1, $created);
SELECT last_insert_rowid();";
                }
                else
                {
                    cmd.CommandText = @"
UPDATE Visitors SET
    PassId=$pass, PassCode=$passCode, PassType=$passType,
    PassStatus=$passStatus, ApprovalStatus=$approval,
    Name=$name, Cnic=$cnic, Phone=$phone, Organization=$org, Purpose=$purpose,
    HostPersonId=$hostPersonId, HostRegistrationNo=$hostReg, HostName=$host,
    HostDepartment=$hostDept, Destination=$dest, AllowedArea=$area, Gate=$gate,
    Status=$status, ValidHours=$hours, ExpectedAtUtc=$expected,
    ValidFromUtc=$validFrom, CheckInUtc=$checkin, CheckOutUtc=$checkout,
    ValidUntilUtc=$validUntil, ApprovedBy=$approvedBy, ApprovedUtc=$approvedUtc,
    RejectedBy=$rejectedBy, RejectedUtc=$rejectedUtc,
    RevokedBy=$revokedBy, RevokedUtc=$revokedUtc, DecisionNote=$note,
    Version=Version+1
WHERE Id=$id AND Version=$version;
SELECT CASE WHEN changes() = 1 THEN $id ELSE -1 END;";
                    cmd.Parameters.AddWithValue("$id", visitor.Id);
                    cmd.Parameters.AddWithValue("$version", visitor.Version);
                }

                AddVisitorParameters(cmd, visitor);
                object? result = cmd.ExecuteScalar();
                int id = result == null ? -1 : Convert.ToInt32(result);
                if (id <= 0) { tx.Rollback(); return -1; }
                tx.Commit();
                return id;
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode is 19 or 5 or 6)
            {
                try { tx.Rollback(); } catch { }
                _logger.LogWarning(ex, "Visitor save rejected by uniqueness/concurrency protection.");
                return -1;
            }
        }
    }

    public VisitorAccessSaveResult SaveVisitorAccessTransition(
        Visitor visitor, AccessLog log, AccessCorrelation correlation)
    {
        if (_connection == null || visitor.Id <= 0 ||
            string.IsNullOrWhiteSpace(correlation.ReplayKey))
            return new(-1, false);

        lock (_sync)
        {
            using var tx = _connection.BeginTransaction(deferred: false);
            try
            {
                using (var replay = _connection.CreateCommand())
                {
                    replay.Transaction = tx;
                    replay.CommandText = @"
SELECT AccessLogId FROM AccessCorrelations
WHERE ReplayKey = $key
   OR (CredentialReference = $credential AND AccessPointId = $point
       AND EXISTS (SELECT 1 FROM AccessLogs a
                   WHERE a.Id = AccessCorrelations.AccessLogId
                     AND a.Direction = $direction
                     AND a.IsSimulated = $simulated)
       AND StartedUtc >= $since)
ORDER BY StartedUtc DESC LIMIT 1;";
                    replay.Parameters.AddWithValue("$key", correlation.ReplayKey);
                    replay.Parameters.AddWithValue("$credential", correlation.CredentialReference ?? "");
                    replay.Parameters.AddWithValue("$point", correlation.AccessPointId);
                    replay.Parameters.AddWithValue("$direction", log.Direction);
                    replay.Parameters.AddWithValue("$simulated", log.IsSimulated ? 1 : 0);
                    replay.Parameters.AddWithValue("$since", log.TimestampUtc.AddSeconds(-3).ToString("o"));
                    object? existing = replay.ExecuteScalar();
                    if (existing != null && existing != DBNull.Value)
                    {
                        tx.Commit();
                        return new(Convert.ToInt32(existing), false);
                    }
                }

                using (var update = _connection.CreateCommand())
                {
                    update.Transaction = tx;
                    update.CommandText = @"
UPDATE Visitors SET
    PassId=$pass, PassCode=$passCode, PassType=$passType,
    PassStatus=$passStatus, ApprovalStatus=$approval,
    Name=$name, Cnic=$cnic, Phone=$phone, Organization=$org, Purpose=$purpose,
    HostPersonId=$hostPersonId, HostRegistrationNo=$hostReg, HostName=$host,
    HostDepartment=$hostDept, Destination=$dest, AllowedArea=$area, Gate=$gate,
    Status=$status, ValidHours=$hours, ExpectedAtUtc=$expected,
    ValidFromUtc=$validFrom, CheckInUtc=$checkin, CheckOutUtc=$checkout,
    ValidUntilUtc=$validUntil, ApprovedBy=$approvedBy, ApprovedUtc=$approvedUtc,
    RejectedBy=$rejectedBy, RejectedUtc=$rejectedUtc,
    RevokedBy=$revokedBy, RevokedUtc=$revokedUtc, DecisionNote=$note,
    Version=Version+1
WHERE Id=$id AND Version=$version;";
                    update.Parameters.AddWithValue("$id", visitor.Id);
                    update.Parameters.AddWithValue("$version", visitor.Version);
                    AddVisitorParameters(update, visitor);
                    if (update.ExecuteNonQuery() != 1)
                    {
                        tx.Rollback();
                        return new(-1, false);
                    }
                }

                int accessId;
                using (var access = _connection.CreateCommand())
                {
                    access.Transaction = tx;
                    access.CommandText = @"
INSERT INTO AccessLogs (TimestampUtc, PersonId, UnknownPersonId, CameraId, Similarity, IsMatch, Direction, LivenessVerified, LivenessScore, Decision, Category, ClipFile, EventClassification, VerificationLevel, RelatedEventId, IsSimulated, SnapshotFile)
VALUES ($ts, $pid, $uid, $cam, $simil, $match, $dir, $live, $score, $dec, $cat, $clip, $cls, $ver, $rel, $sim, $snap);
SELECT last_insert_rowid();";
                    AddAccessLogParameters(access, log);
                    accessId = Convert.ToInt32(access.ExecuteScalar());
                }

                using (var corr = _connection.CreateCommand())
                {
                    corr.Transaction = tx;
                    corr.CommandText = @"
INSERT INTO AccessCorrelations
(AccessLogId, ReplayKey, CredentialReference, CredentialPersonId, VisitorId, AccessPointId,
 FaceVerificationRequired, State, StartedUtc, ExpiresUtc, CompletedUtc,
 FaceObservationId, FacePersonId, FaceCameraId, Reason, Version,
 DoorControllerId, DoorCommandState, DoorCommandToken,
 DoorCommandClaimedUtc, DoorCommandCompletedUtc, DoorCommandError)
VALUES
($access, $key, $credential, $person, $visitor, $point,
 $required, $state, $started, $expires, $completed,
 $observation, $facePerson, $faceCamera, $reason, $version,
 $controller, $doorState, $doorToken,
 $claimed, $doorCompleted, $doorError);";
                    AddCorrelationParameters(corr, accessId, correlation);
                    corr.ExecuteNonQuery();
                }

                tx.Commit();
                return new(accessId, true);
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode is 19 or 5 or 6)
            {
                try { tx.Rollback(); } catch { }
                _logger.LogWarning(ex,
                    "Visitor gate transaction rejected by replay/concurrency protection.");
                return new(-1, false);
            }
        }
    }

    private static void AddVisitorParameters(SqliteCommand cmd, Visitor visitor)
    {
        cmd.Parameters.AddWithValue("$pass", visitor.PassId);
        cmd.Parameters.AddWithValue("$passCode", visitor.PassCode ?? "");
        cmd.Parameters.AddWithValue("$passType", visitor.PassType ?? "Barcode");
        cmd.Parameters.AddWithValue("$passStatus", visitor.PassStatus);
        cmd.Parameters.AddWithValue("$approval", visitor.ApprovalStatus);
        cmd.Parameters.AddWithValue("$name", visitor.Name);
        cmd.Parameters.AddWithValue("$cnic", visitor.Cnic);
        cmd.Parameters.AddWithValue("$phone", visitor.Phone ?? "");
        cmd.Parameters.AddWithValue("$org", visitor.Organization ?? "");
        cmd.Parameters.AddWithValue("$purpose", visitor.Purpose ?? "");
        cmd.Parameters.AddWithValue("$hostPersonId", (object?)visitor.HostPersonId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$hostReg", visitor.HostRegistrationNo ?? "");
        cmd.Parameters.AddWithValue("$host", visitor.HostName ?? "");
        cmd.Parameters.AddWithValue("$hostDept", visitor.HostDepartment ?? "");
        cmd.Parameters.AddWithValue("$dest", visitor.Destination ?? "");
        cmd.Parameters.AddWithValue("$area", visitor.AllowedArea ?? "");
        cmd.Parameters.AddWithValue("$gate", visitor.Gate ?? "");
        cmd.Parameters.AddWithValue("$status", visitor.Status);
        cmd.Parameters.AddWithValue("$hours", visitor.ValidHours);
        cmd.Parameters.AddWithValue("$expected", DbTime(visitor.ExpectedAtUtc));
        cmd.Parameters.AddWithValue("$validFrom", DbTime(visitor.ValidFromUtc));
        cmd.Parameters.AddWithValue("$checkin", DbTime(visitor.CheckInUtc));
        cmd.Parameters.AddWithValue("$checkout", DbTime(visitor.CheckOutUtc));
        cmd.Parameters.AddWithValue("$validUntil", DbTime(visitor.ValidUntilUtc));
        cmd.Parameters.AddWithValue("$approvedBy", visitor.ApprovedBy ?? "");
        cmd.Parameters.AddWithValue("$approvedUtc", DbTime(visitor.ApprovedUtc));
        cmd.Parameters.AddWithValue("$rejectedBy", visitor.RejectedBy ?? "");
        cmd.Parameters.AddWithValue("$rejectedUtc", DbTime(visitor.RejectedUtc));
        cmd.Parameters.AddWithValue("$revokedBy", visitor.RevokedBy ?? "");
        cmd.Parameters.AddWithValue("$revokedUtc", DbTime(visitor.RevokedUtc));
        cmd.Parameters.AddWithValue("$note", visitor.DecisionNote ?? "");
        cmd.Parameters.AddWithValue("$created", visitor.CreatedUtc.ToUniversalTime().ToString("o"));
    }

    private static object DbTime(DateTime? value) =>
        value.HasValue ? value.Value.ToUniversalTime().ToString("o") : DBNull.Value;

    private static DateTime? ReadUtc(SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal)
            ? null
            : DateTime.Parse(reader.GetString(ordinal), CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind).ToUniversalTime();

    private static Visitor ReadVisitor(SqliteDataReader reader) => new()
    {
        Id = reader.GetInt32(0),
        PassId = reader.GetString(1),
        PassCode = reader.GetString(2),
        PassType = reader.GetString(3),
        PassStatus = reader.GetString(4),
        ApprovalStatus = reader.GetString(5),
        Name = reader.GetString(6),
        Cnic = reader.GetString(7),
        Phone = reader.GetString(8),
        Organization = reader.GetString(9),
        Purpose = reader.GetString(10),
        HostPersonId = reader.IsDBNull(11) ? null : reader.GetInt32(11),
        HostRegistrationNo = reader.GetString(12),
        HostName = reader.GetString(13),
        HostDepartment = reader.GetString(14),
        Destination = reader.GetString(15),
        AllowedArea = reader.GetString(16),
        Gate = reader.GetString(17),
        Status = reader.GetString(18),
        ValidHours = reader.GetInt32(19),
        ExpectedAtUtc = ReadUtc(reader, 20),
        ValidFromUtc = ReadUtc(reader, 21),
        CheckInUtc = ReadUtc(reader, 22),
        CheckOutUtc = ReadUtc(reader, 23),
        ValidUntilUtc = ReadUtc(reader, 24),
        ApprovedBy = reader.GetString(25),
        ApprovedUtc = ReadUtc(reader, 26),
        RejectedBy = reader.GetString(27),
        RejectedUtc = ReadUtc(reader, 28),
        RevokedBy = reader.GetString(29),
        RevokedUtc = ReadUtc(reader, 30),
        DecisionNote = reader.GetString(31),
        Version = reader.GetInt32(32),
        CreatedUtc = ReadUtc(reader, 33) ?? DateTime.UtcNow
    };

    public int SaveAuditEntry(AuditEntry entry)
    {
        if (_connection == null) return -1;
        AuditText.Bounded(entry);

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = @"
INSERT INTO AuditLogs (TimestampUtc, Username, Action, Target, Details)
VALUES ($ts, $user, $action, $target, $details);
SELECT last_insert_rowid();";
            cmd.Parameters.AddWithValue("$ts", entry.TimestampUtc.ToString("o"));
            cmd.Parameters.AddWithValue("$user", entry.Username);
            cmd.Parameters.AddWithValue("$action", entry.Action);
            cmd.Parameters.AddWithValue("$target", entry.Target);
            cmd.Parameters.AddWithValue("$details", entry.Details);

            return Convert.ToInt32(cmd.ExecuteScalar());
        }
    }

    public IEnumerable<AuditEntry> GetRecentAuditEntries(int limit)
    {
        var list = new List<AuditEntry>();
        if (_connection == null) return list;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = @"
SELECT Id, TimestampUtc, Username, Action, Target, Details
FROM AuditLogs ORDER BY Id DESC LIMIT $limit;";
            cmd.Parameters.AddWithValue("$limit", limit);

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new AuditEntry
                {
                    Id = reader.GetInt32(0),
                    TimestampUtc = DateTime.Parse(reader.GetString(1)),
                    Username = reader.GetString(2),
                    Action = reader.GetString(3),
                    Target = reader.GetString(4),
                    Details = reader.GetString(5)
                });
            }
        }
        return list;
    }

    public void Dispose()
    {
        _connection?.Dispose();
        GC.SuppressFinalize(this);
    }
}


