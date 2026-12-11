using CampusGuard.Core.Application.Audit;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;
using Npgsql;
using NpgsqlTypes;
using Microsoft.Extensions.Logging;

namespace CampusGuard.Infrastructure.Persistence;

public class PostgreSqlFaceDatabase : IFaceDatabase, IDisposable
{
    private readonly ILogger<PostgreSqlFaceDatabase> _logger;
    private readonly string _connectionString;
    private readonly object _sync = new();

    public bool IsAvailable { get; private set; }

    private const string SchemaSql = @"
-- 1. AI Models
CREATE TABLE IF NOT EXISTS AI_Models (
    Id SERIAL PRIMARY KEY,
    Name VARCHAR(100) NOT NULL UNIQUE,
    Type VARCHAR(50) NOT NULL,
    Version VARCHAR(50) NOT NULL,
    Dimension INTEGER NOT NULL,
    AcceptThreshold FLOAT NOT NULL,
    ReviewThreshold FLOAT NOT NULL,
    IsActive BOOLEAN NOT NULL DEFAULT TRUE,
    CreatedUtc TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP
);

-- 2. Persons
CREATE TABLE IF NOT EXISTS Persons (
    Id SERIAL PRIMARY KEY,
    RegistrationNo VARCHAR(100) NOT NULL UNIQUE,
    Name VARCHAR(255) NOT NULL,
    PersonType VARCHAR(50) NOT NULL,
    CampusId INTEGER NOT NULL,
    DepartmentId INTEGER NOT NULL,
    Status VARCHAR(20) NOT NULL DEFAULT 'Active',
    ValidFrom TIMESTAMP WITH TIME ZONE NOT NULL,
    ValidTo TIMESTAMP WITH TIME ZONE NOT NULL,
    CreatedUtc TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP
);

-- 3. Face Profiles
CREATE TABLE IF NOT EXISTS FaceProfiles (
    Id SERIAL PRIMARY KEY,
    PersonId INTEGER NOT NULL REFERENCES Persons(Id) ON DELETE CASCADE,
    EnrollQualityScore FLOAT NOT NULL,
    IsDefault BOOLEAN NOT NULL DEFAULT TRUE,
    CreatedUtc TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP
);

-- 4. Face Embeddings
CREATE TABLE IF NOT EXISTS FaceEmbeddings (
    Id SERIAL PRIMARY KEY,
    ProfileId INTEGER NOT NULL REFERENCES FaceProfiles(Id) ON DELETE CASCADE,
    ModelId INTEGER NOT NULL REFERENCES AI_Models(Id),
    SourceFile VARCHAR(255) NOT NULL,
    FileSha256 VARCHAR(64) NOT NULL,
    Embedding BYTEA NOT NULL,
    CreatedUtc TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP
);

-- 5. Unknown Persons
CREATE TABLE IF NOT EXISTS UnknownPersons (
    Id SERIAL PRIMARY KEY,
    FirstSeenUtc TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
    LastSeenUtc TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
    SeenCount INTEGER NOT NULL DEFAULT 1,
    BestSnapshotFile VARCHAR(255) NOT NULL,
    CameraId VARCHAR(100) NOT NULL DEFAULT '',
    Status VARCHAR(20) NOT NULL DEFAULT 'New',
    Note VARCHAR(500) NOT NULL DEFAULT '',
    ReviewedBy VARCHAR(100) NULL,
    ReviewedUtc TIMESTAMP WITH TIME ZONE NULL,
    EnrolledPersonId INTEGER NULL
);

-- 5b. Plate Watchlist (ANPR) - P2d
CREATE TABLE IF NOT EXISTS PlateWatchlist (
    Id SERIAL PRIMARY KEY,
    Plate VARCHAR(30) NOT NULL,
    PlateKey VARCHAR(30) NOT NULL UNIQUE,
    Category VARCHAR(20) NOT NULL,
    Notes VARCHAR(500) NULL,
    CreatedBy VARCHAR(100) NOT NULL DEFAULT '',
    CreatedUtc TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP
);

-- 5c. Registered Vehicles - U14.3
CREATE TABLE IF NOT EXISTS RegisteredVehicles (
    Id SERIAL PRIMARY KEY,
    Plate VARCHAR(30) NOT NULL,
    PlateKey VARCHAR(30) NOT NULL UNIQUE,
    OwnershipType VARCHAR(30) NOT NULL,
    OwnerPersonId INTEGER NULL REFERENCES Persons(Id) ON DELETE SET NULL,
    Department VARCHAR(150) NOT NULL DEFAULT '',
    VehicleType VARCHAR(30) NOT NULL DEFAULT 'Car',
    MakeModel VARCHAR(150) NOT NULL DEFAULT '',
    Color VARCHAR(60) NOT NULL DEFAULT '',
    RegistrationNumber VARCHAR(100) NOT NULL DEFAULT '',
    ValidFromUtc TIMESTAMPTZ NOT NULL,
    ValidUntilUtc TIMESTAMPTZ NOT NULL,
    Status VARCHAR(20) NOT NULL DEFAULT 'Active',
    SecurityCategory VARCHAR(20) NOT NULL DEFAULT 'Normal',
    AllowedGates VARCHAR(500) NOT NULL DEFAULT '',
    Notes TEXT NOT NULL DEFAULT '',
    CreatedBy VARCHAR(100) NOT NULL DEFAULT '',
    CreatedUtc TIMESTAMPTZ NOT NULL,
    UpdatedBy VARCHAR(100) NOT NULL DEFAULT '',
    UpdatedUtc TIMESTAMPTZ NOT NULL
);

CREATE INDEX IF NOT EXISTS IX_RegisteredVehicles_Status
    ON RegisteredVehicles(Status, ValidUntilUtc);
CREATE INDEX IF NOT EXISTS IX_RegisteredVehicles_OwnerPersonId
    ON RegisteredVehicles(OwnerPersonId);

-- 6. Access Logs
CREATE TABLE IF NOT EXISTS AccessLogs (
    Id SERIAL PRIMARY KEY,
    TimestampUtc TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
    PersonId INTEGER REFERENCES Persons(Id),
    UnknownPersonId INTEGER REFERENCES UnknownPersons(Id),
    CameraId VARCHAR(100) NOT NULL,
    Similarity FLOAT NOT NULL,
    IsMatch BOOLEAN NOT NULL,
    Direction VARCHAR(10) NOT NULL,
    LivenessVerified BOOLEAN NOT NULL DEFAULT FALSE,
    LivenessScore FLOAT NULL,
    Decision VARCHAR(20) NOT NULL,
    Category VARCHAR(20) NOT NULL DEFAULT 'Normal',
    ClipFile VARCHAR(255) NULL,
    EventClassification VARCHAR(20) NOT NULL DEFAULT 'Observation',
    VerificationLevel VARCHAR(20) NOT NULL DEFAULT 'Unverified',
    RelatedEventId INTEGER NULL,
    IsSimulated BOOLEAN NOT NULL DEFAULT FALSE,
    SnapshotFile VARCHAR(255) NULL
);

-- P8a. Durable atomic card/face correlation and one-shot door command state.
CREATE TABLE IF NOT EXISTS AccessCorrelations (
    AccessLogId INTEGER PRIMARY KEY REFERENCES AccessLogs(Id),
    ReplayKey VARCHAR(128) NOT NULL UNIQUE,
    CredentialReference VARCHAR(64) NOT NULL DEFAULT '',
    CredentialPersonId INTEGER NULL,
    VisitorId INTEGER NULL,
    AccessPointId VARCHAR(200) NOT NULL,
    FaceVerificationRequired BOOLEAN NOT NULL DEFAULT FALSE,
    State VARCHAR(32) NOT NULL,
    StartedUtc TIMESTAMPTZ NOT NULL,
    ExpiresUtc TIMESTAMPTZ NULL,
    CompletedUtc TIMESTAMPTZ NULL,
    FaceObservationId INTEGER NULL,
    FacePersonId INTEGER NULL,
    FaceCameraId VARCHAR(200) NOT NULL DEFAULT '',
    Reason TEXT NOT NULL DEFAULT '',
    Version INTEGER NOT NULL DEFAULT 1,
    DoorControllerId VARCHAR(200) NOT NULL DEFAULT '',
    DoorCommandState VARCHAR(32) NOT NULL DEFAULT 'NotRequested',
    DoorCommandToken VARCHAR(64) NOT NULL DEFAULT '',
    DoorCommandClaimedUtc TIMESTAMPTZ NULL,
    DoorCommandCompletedUtc TIMESTAMPTZ NULL,
    DoorCommandError TEXT NOT NULL DEFAULT ''
);

CREATE INDEX IF NOT EXISTS IX_AccessCorrelations_StateExpiry
    ON AccessCorrelations(State, ExpiresUtc);
CREATE INDEX IF NOT EXISTS IX_AccessCorrelations_AccessPoint
    ON AccessCorrelations(AccessPointId, State);
CREATE UNIQUE INDEX IF NOT EXISTS UX_AccessCorrelations_FaceObservation
    ON AccessCorrelations(FaceObservationId)
    WHERE FaceObservationId IS NOT NULL;

-- 7. Device Health
CREATE TABLE IF NOT EXISTS AlertRules (
    Id SERIAL PRIMARY KEY,
    RuleKey VARCHAR(40) NOT NULL,
    DisplayName VARCHAR(100) NOT NULL,
    Enabled BOOLEAN NOT NULL DEFAULT TRUE,
    Recipients VARCHAR(500) NOT NULL DEFAULT '',
    CooldownMinutes INT NOT NULL DEFAULT 10,
    ThresholdMinutes INT NOT NULL DEFAULT 0);

CREATE TABLE IF NOT EXISTS NotificationLog (
    Id SERIAL PRIMARY KEY,
    TimestampUtc TIMESTAMPTZ NOT NULL,
    RuleKey VARCHAR(40) NOT NULL,
    Subject VARCHAR(300) NOT NULL,
    Channel VARCHAR(20) NOT NULL,
    Status VARCHAR(10) NOT NULL,
    Error TEXT NULL,
    Recipients TEXT NOT NULL DEFAULT '',
    Body TEXT NOT NULL DEFAULT '',
    AttemptCount INTEGER NOT NULL DEFAULT 0,
    NextAttemptUtc TIMESTAMPTZ NULL,
    IdempotencyKey VARCHAR(64) NOT NULL DEFAULT '',
    LeaseOwner VARCHAR(200) NULL,
    LeaseExpiresUtc TIMESTAMPTZ NULL,
    LastAttemptUtc TIMESTAMPTZ NULL,
    FailureKind VARCHAR(30) NULL,
    CompletedUtc TIMESTAMPTZ NULL);

CREATE TABLE IF NOT EXISTS NotificationDeliveryAttempts (
    Id SERIAL PRIMARY KEY,
    NotificationId INTEGER NOT NULL,
    AttemptNumber INTEGER NOT NULL,
    StartedUtc TIMESTAMPTZ NOT NULL,
    CompletedUtc TIMESTAMPTZ NOT NULL,
    WorkerId VARCHAR(200) NOT NULL,
    Outcome VARCHAR(30) NOT NULL,
    FailureKind VARCHAR(30) NULL,
    Error TEXT NULL,
    LeaseRecovered BOOLEAN NOT NULL DEFAULT FALSE);

CREATE TABLE IF NOT EXISTS DeviceHealth (
    Id SERIAL PRIMARY KEY,
    DeviceId VARCHAR(100) NOT NULL UNIQUE,
    DeviceType VARCHAR(50) NOT NULL,
    IsOnline BOOLEAN NOT NULL,
    Fps FLOAT NULL,
    Resolution VARCHAR(50) NULL,
    ReconnectCount INTEGER NULL,
    EmptyReads INTEGER NULL,
    Details VARCHAR(300) NULL,
    LastSeenUtc TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
    LastFrameUtc TIMESTAMP WITH TIME ZONE NULL
);

-- 8. Watchlists
CREATE TABLE IF NOT EXISTS Watchlists (
    Id SERIAL PRIMARY KEY,
    Name VARCHAR(100) NOT NULL UNIQUE,
    AlertLevel VARCHAR(20) NOT NULL DEFAULT 'Medium',
    CreatedUtc TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP
);

-- 9. Watchlist Entries
CREATE TABLE IF NOT EXISTS WatchlistEntries (
    Id SERIAL PRIMARY KEY,
    WatchlistId INTEGER NOT NULL REFERENCES Watchlists(Id) ON DELETE CASCADE,
    PersonId INTEGER NOT NULL REFERENCES Persons(Id) ON DELETE CASCADE,
    Notes TEXT NULL
);

-- 10. Alerts
CREATE TABLE IF NOT EXISTS Alerts (
    Id SERIAL PRIMARY KEY,
    TimestampUtc TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
    AlertSource VARCHAR(100) NOT NULL,
    Message TEXT NOT NULL,
    AlertLevel VARCHAR(20) NOT NULL,
    IsAcknowledged BOOLEAN NOT NULL DEFAULT FALSE,
    AccessLogId INTEGER REFERENCES AccessLogs(Id)
);

-- 10b. Incident Management (P4a)
CREATE TABLE IF NOT EXISTS Incidents (
    Id SERIAL PRIMARY KEY,
    IncidentNumber VARCHAR(40) NOT NULL UNIQUE,
    Title VARCHAR(180) NOT NULL,
    Description TEXT NOT NULL DEFAULT '',
    Category VARCHAR(40) NOT NULL DEFAULT 'Other',
    Severity VARCHAR(20) NOT NULL DEFAULT 'Medium',
    Status VARCHAR(20) NOT NULL DEFAULT 'New',
    AssignedTo VARCHAR(100) NOT NULL DEFAULT '',
    CreatedBy VARCHAR(100) NOT NULL DEFAULT '',
    CreatedUtc TIMESTAMPTZ NOT NULL,
    UpdatedUtc TIMESTAMPTZ NOT NULL,
    ResolvedUtc TIMESTAMPTZ NULL,
    ResolutionSummary TEXT NOT NULL DEFAULT '');

CREATE TABLE IF NOT EXISTS IncidentLinks (
    Id SERIAL PRIMARY KEY,
    IncidentId INTEGER NOT NULL REFERENCES Incidents(Id) ON DELETE CASCADE,
    LinkType VARCHAR(30) NOT NULL,
    ReferenceId INTEGER NOT NULL DEFAULT 0,
    ReferenceKey VARCHAR(255) NOT NULL DEFAULT '',
    DisplayLabel VARCHAR(300) NOT NULL DEFAULT '',
    CreatedUtc TIMESTAMPTZ NOT NULL,
    UNIQUE (IncidentId, LinkType, ReferenceId, ReferenceKey));

CREATE TABLE IF NOT EXISTS IncidentNotes (
    Id SERIAL PRIMARY KEY,
    IncidentId INTEGER NOT NULL REFERENCES Incidents(Id) ON DELETE CASCADE,
    NoteType VARCHAR(30) NOT NULL DEFAULT 'Comment',
    Text TEXT NOT NULL,
    CreatedBy VARCHAR(100) NOT NULL DEFAULT '',
    CreatedUtc TIMESTAMPTZ NOT NULL);

CREATE INDEX IF NOT EXISTS IX_Incidents_UpdatedUtc ON Incidents(UpdatedUtc);
CREATE INDEX IF NOT EXISTS IX_Incidents_Status ON Incidents(Status);
CREATE INDEX IF NOT EXISTS IX_IncidentLinks_IncidentId ON IncidentLinks(IncidentId);
CREATE INDEX IF NOT EXISTS IX_IncidentLinks_Reference ON IncidentLinks(LinkType, ReferenceId, ReferenceKey);
CREATE UNIQUE INDEX IF NOT EXISTS UX_IncidentLinks_Alert ON IncidentLinks(LinkType, ReferenceId) WHERE LinkType = 'Alert' AND ReferenceId > 0;
CREATE INDEX IF NOT EXISTS IX_IncidentNotes_IncidentId ON IncidentNotes(IncidentId);

CREATE TABLE IF NOT EXISTS IncidentEvidence (
    Id SERIAL PRIMARY KEY,
    IncidentId INTEGER NOT NULL REFERENCES Incidents(Id) ON DELETE CASCADE,
    EvidenceType VARCHAR(30) NOT NULL,
    StorageArea VARCHAR(30) NOT NULL,
    FileName VARCHAR(500) NOT NULL,
    SourceType VARCHAR(30) NOT NULL DEFAULT '',
    SourceId INTEGER NOT NULL DEFAULT 0,
    DisplayName VARCHAR(300) NOT NULL DEFAULT '',
    Status VARCHAR(20) NOT NULL DEFAULT 'Pending',
    Sha256 VARCHAR(64) NOT NULL DEFAULT '',
    FileSizeBytes BIGINT NOT NULL DEFAULT 0,
    HoldReason TEXT NOT NULL DEFAULT '',
    HeldBy VARCHAR(100) NOT NULL DEFAULT '',
    HeldUtc TIMESTAMPTZ NOT NULL,
    ReleasedBy VARCHAR(100) NOT NULL DEFAULT '',
    ReleasedUtc TIMESTAMPTZ NULL,
    ReleaseReason TEXT NOT NULL DEFAULT '',
    CreatedUtc TIMESTAMPTZ NOT NULL,
    UpdatedUtc TIMESTAMPTZ NOT NULL,
    UNIQUE (IncidentId, StorageArea, FileName));
CREATE INDEX IF NOT EXISTS IX_IncidentEvidence_IncidentId ON IncidentEvidence(IncidentId);
CREATE INDEX IF NOT EXISTS IX_IncidentEvidence_Active ON IncidentEvidence(Status, StorageArea, FileName);

-- 11. Notifications
CREATE TABLE IF NOT EXISTS Notifications (
    Id SERIAL PRIMARY KEY,
    AlertId INTEGER NOT NULL REFERENCES Alerts(Id) ON DELETE CASCADE,
    Channel VARCHAR(50) NOT NULL,
    Recipient VARCHAR(255) NOT NULL,
    Status VARCHAR(20) NOT NULL,
    SentUtc TIMESTAMP WITH TIME ZONE NULL,
    ErrorMessage TEXT NULL
);

-- 12. Transactional Outbox
CREATE TABLE IF NOT EXISTS OutboxMessages (
    Id UUID PRIMARY KEY,
    Type VARCHAR(255) NOT NULL,
    Content TEXT NOT NULL,
    CreatedUtc TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
    ProcessedUtc TIMESTAMP WITH TIME ZONE NULL,
    Error TEXT NULL
);

-- 13. Plate Events (ANPR)
CREATE TABLE IF NOT EXISTS PlateEvents (
    Id SERIAL PRIMARY KEY,
    TimestampUtc TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
    PlateText VARCHAR(20) NOT NULL,
    CameraId VARCHAR(100) NOT NULL,
    Score FLOAT NOT NULL,
    Category VARCHAR(20) NOT NULL DEFAULT 'Normal',
    Decision VARCHAR(20) NOT NULL,
    Direction VARCHAR(10) NOT NULL DEFAULT 'Entry',
    ClipFile VARCHAR(255) NULL
);

-- 14. Cameras
CREATE TABLE IF NOT EXISTS Cameras (
    Id SERIAL PRIMARY KEY,
    Name VARCHAR(100) NOT NULL,
    Source VARCHAR(255) NOT NULL,
    SourceCredential TEXT NOT NULL DEFAULT '',
    Enabled BOOLEAN NOT NULL,
    ShowPreview BOOLEAN NOT NULL,
    Direction VARCHAR(20) NOT NULL,
    Purpose VARCHAR(20) NOT NULL,
    OperationalPurpose VARCHAR(30) NOT NULL DEFAULT 'Observation',
    IsEntryExitSource BOOLEAN NOT NULL DEFAULT FALSE,
    AssociatedAccessPointId VARCHAR(100) NOT NULL DEFAULT '',
    RestrictedAreaId INTEGER NULL,
    DoorControllerId VARCHAR(100) NOT NULL DEFAULT '');

CREATE TABLE IF NOT EXISTS RestrictedAreas (
    Id SERIAL PRIMARY KEY,
    Name VARCHAR(100) NOT NULL,
    Description VARCHAR(500) NOT NULL DEFAULT '',
    Enabled BOOLEAN NOT NULL DEFAULT TRUE);

CREATE TABLE IF NOT EXISTS RestrictedAreaMembers (
    Id SERIAL PRIMARY KEY,
    AreaId INTEGER NOT NULL REFERENCES RestrictedAreas(Id),
    PersonId INTEGER NOT NULL REFERENCES Persons(Id));

CREATE INDEX IF NOT EXISTS IX_RestrictedAreaMembers_AreaId ON RestrictedAreaMembers(AreaId);

-- P10a. Reusable access profiles, targets, weekly schedules and blackout dates.
CREATE TABLE IF NOT EXISTS AccessProfiles (
    Id SERIAL PRIMARY KEY,
    Name VARCHAR(160) NOT NULL,
    Description TEXT NOT NULL DEFAULT '',
    Enabled BOOLEAN NOT NULL DEFAULT TRUE,
    SubjectType VARCHAR(30) NOT NULL,
    SubjectId INTEGER NULL,
    SubjectKey VARCHAR(160) NOT NULL DEFAULT '',
    ValidFromUtc TIMESTAMPTZ NULL,
    ValidUntilUtc TIMESTAMPTZ NULL,
    Priority INTEGER NOT NULL DEFAULT 100,
    CreatedUtc TIMESTAMPTZ NOT NULL,
    UpdatedUtc TIMESTAMPTZ NOT NULL);

CREATE TABLE IF NOT EXISTS AccessProfileTargets (
    Id SERIAL PRIMARY KEY,
    AccessProfileId INTEGER NOT NULL REFERENCES AccessProfiles(Id),
    TargetType VARCHAR(30) NOT NULL,
    TargetKey VARCHAR(200) NOT NULL,
    UNIQUE (AccessProfileId, TargetType, TargetKey));

CREATE TABLE IF NOT EXISTS AccessScheduleWindows (
    Id SERIAL PRIMARY KEY,
    AccessProfileId INTEGER NOT NULL REFERENCES AccessProfiles(Id),
    DayOfWeek INTEGER NOT NULL,
    StartMinute INTEGER NOT NULL,
    EndMinute INTEGER NOT NULL,
    UNIQUE (AccessProfileId, DayOfWeek, StartMinute, EndMinute));

CREATE TABLE IF NOT EXISTS AccessBlackoutDates (
    Id SERIAL PRIMARY KEY,
    AccessProfileId INTEGER NOT NULL REFERENCES AccessProfiles(Id),
    DateUtc DATE NOT NULL,
    Reason TEXT NOT NULL DEFAULT '',
    UNIQUE (AccessProfileId, DateUtc));

CREATE INDEX IF NOT EXISTS IX_AccessProfiles_Subject ON AccessProfiles(Enabled, SubjectType, SubjectId, SubjectKey);
CREATE INDEX IF NOT EXISTS IX_AccessProfileTargets_Target ON AccessProfileTargets(TargetType, TargetKey);
CREATE INDEX IF NOT EXISTS IX_AccessScheduleWindows_Profile ON AccessScheduleWindows(AccessProfileId, DayOfWeek);
CREATE INDEX IF NOT EXISTS IX_AccessBlackoutDates_Profile ON AccessBlackoutDates(AccessProfileId, DateUtc);

-- 15. Users
CREATE TABLE IF NOT EXISTS Users (
    Id SERIAL PRIMARY KEY,
    Username VARCHAR(100) NOT NULL UNIQUE,
    PasswordHash VARCHAR(255) NOT NULL,
    DisplayName VARCHAR(255) NOT NULL,
    Role VARCHAR(50) NOT NULL DEFAULT 'Viewer',
    IsActive BOOLEAN NOT NULL DEFAULT TRUE,
    MustChangePassword BOOLEAN NOT NULL DEFAULT TRUE,
    CreatedUtc TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
    LastLoginUtc TIMESTAMP WITH TIME ZONE NULL);

-- 16. User Camera Assignments (Sub Control Room scope; keys on the
--     camera NAME string, matching AccessLogs/PlateEvents.CameraId)
CREATE TABLE IF NOT EXISTS UserCameras (
    Id SERIAL PRIMARY KEY,
    UserId INTEGER NOT NULL REFERENCES Users(Id) ON DELETE CASCADE,
    CameraName VARCHAR(100) NOT NULL,
    UNIQUE (UserId, CameraName));

-- 17. User Person Assignments (Sub Control Room scope)
CREATE TABLE IF NOT EXISTS UserPersons (
    Id SERIAL PRIMARY KEY,
    UserId INTEGER NOT NULL REFERENCES Users(Id) ON DELETE CASCADE,
    PersonId INTEGER NOT NULL REFERENCES Persons(Id) ON DELETE CASCADE,
    UNIQUE (UserId, PersonId));

-- 18. Audit Trail (dashboard/admin actions - who did what)
CREATE TABLE IF NOT EXISTS AuditLogs (
    Id SERIAL PRIMARY KEY,
    TimestampUtc TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
    Username TEXT NOT NULL,
    Action TEXT NOT NULL,
    Target TEXT NOT NULL DEFAULT '',
    Details TEXT NOT NULL DEFAULT '');

-- SEC-1: same unbounded column types as SQLite (rows are clipped by
-- AuditText.Bounded before every insert), and the trail is append-only.
ALTER TABLE AuditLogs ALTER COLUMN Username TYPE TEXT;
ALTER TABLE AuditLogs ALTER COLUMN Action TYPE TEXT;
ALTER TABLE AuditLogs ALTER COLUMN Target TYPE TEXT;
ALTER TABLE AuditLogs ALTER COLUMN Details TYPE TEXT;
CREATE OR REPLACE FUNCTION auditlogs_append_only() RETURNS trigger
LANGUAGE plpgsql AS $fn$ BEGIN RAISE EXCEPTION 'AuditLogs is append-only'; END; $fn$;
DO $do$ BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_trigger WHERE tgname = 'auditlogs_no_update_delete') THEN
        CREATE TRIGGER auditlogs_no_update_delete BEFORE UPDATE OR DELETE ON AuditLogs
        FOR EACH ROW EXECUTE FUNCTION auditlogs_append_only();
    END IF;
END $do$;

-- Physical access credentials (P1): one row per card/fob; CredentialId
-- is the value the reader transmits. PersonId is soft (no FK) so person
-- deletion never breaks; an orphaned credential can never grant.
CREATE TABLE IF NOT EXISTS Credentials (
    Id SERIAL PRIMARY KEY,
    CredentialId VARCHAR(100) NOT NULL UNIQUE,
    Type VARCHAR(30) NOT NULL DEFAULT 'RfidCard',
    PersonId INTEGER NULL,
    Status VARCHAR(20) NOT NULL DEFAULT 'Active',
    ValidFrom TIMESTAMP WITH TIME ZONE NOT NULL,
    ValidTo TIMESTAMP WITH TIME ZONE NOT NULL,
    Notes VARCHAR(500) NOT NULL DEFAULT '',
    CreatedUtc TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP);

-- Visitor passes (P2a): database-backed reception desk ledger,
-- replacing the old in-memory session list.
CREATE TABLE IF NOT EXISTS Visitors (
    Id SERIAL PRIMARY KEY,
    PassId VARCHAR(40) NOT NULL UNIQUE,
    PassCode VARCHAR(80) NOT NULL DEFAULT '',
    PassType VARCHAR(20) NOT NULL DEFAULT 'Barcode',
    PassStatus VARCHAR(30) NOT NULL DEFAULT 'Not Issued',
    ApprovalStatus VARCHAR(20) NOT NULL DEFAULT 'Pending',
    Name VARCHAR(255) NOT NULL,
    Cnic VARCHAR(60) NOT NULL,
    Phone VARCHAR(40) NOT NULL DEFAULT '',
    Organization VARCHAR(255) NOT NULL DEFAULT '',
    Purpose VARCHAR(100) NOT NULL DEFAULT '',
    HostPersonId INTEGER NULL,
    HostRegistrationNo VARCHAR(100) NOT NULL DEFAULT '',
    HostName VARCHAR(255) NOT NULL DEFAULT '',
    HostDepartment VARCHAR(255) NOT NULL DEFAULT '',
    Destination VARCHAR(255) NOT NULL DEFAULT '',
    AllowedArea VARCHAR(255) NOT NULL DEFAULT '',
    Gate VARCHAR(100) NOT NULL DEFAULT '',
    Status VARCHAR(20) NOT NULL DEFAULT 'Expected',
    ValidHours INTEGER NOT NULL DEFAULT 4,
    ExpectedAtUtc TIMESTAMP WITH TIME ZONE NULL,
    ValidFromUtc TIMESTAMP WITH TIME ZONE NULL,
    CheckInUtc TIMESTAMP WITH TIME ZONE NULL,
    CheckOutUtc TIMESTAMP WITH TIME ZONE NULL,
    ValidUntilUtc TIMESTAMP WITH TIME ZONE NULL,
    ApprovedBy VARCHAR(100) NOT NULL DEFAULT '',
    ApprovedUtc TIMESTAMP WITH TIME ZONE NULL,
    RejectedBy VARCHAR(100) NOT NULL DEFAULT '',
    RejectedUtc TIMESTAMP WITH TIME ZONE NULL,
    RevokedBy VARCHAR(100) NOT NULL DEFAULT '',
    RevokedUtc TIMESTAMP WITH TIME ZONE NULL,
    DecisionNote VARCHAR(1000) NOT NULL DEFAULT '',
    Version INTEGER NOT NULL DEFAULT 1,
    CreatedUtc TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP);

-- Additive migrations for databases created before these columns
-- existed (CREATE TABLE IF NOT EXISTS does not alter existing tables).
ALTER TABLE AccessLogs ADD COLUMN IF NOT EXISTS Category VARCHAR(20) NOT NULL DEFAULT 'Normal';
ALTER TABLE PlateEvents ADD COLUMN IF NOT EXISTS Direction VARCHAR(10) NOT NULL DEFAULT 'Entry';
ALTER TABLE PlateEvents ADD COLUMN IF NOT EXISTS CropFile TEXT NULL;
ALTER TABLE PlateEvents ADD COLUMN IF NOT EXISTS CropStatus TEXT NOT NULL DEFAULT 'Unrecorded';
ALTER TABLE PlateEvents ADD COLUMN IF NOT EXISTS ObservationSource TEXT NOT NULL DEFAULT '';
ALTER TABLE AccessLogs ADD COLUMN IF NOT EXISTS EventClassification VARCHAR(20) NOT NULL DEFAULT 'Observation';
ALTER TABLE AccessLogs ADD COLUMN IF NOT EXISTS VerificationLevel VARCHAR(20) NOT NULL DEFAULT 'Unverified';
ALTER TABLE Cameras ADD COLUMN IF NOT EXISTS OperationalPurpose VARCHAR(30) NOT NULL DEFAULT 'Observation';
ALTER TABLE Cameras ADD COLUMN IF NOT EXISTS IsEntryExitSource BOOLEAN NOT NULL DEFAULT FALSE;
ALTER TABLE AccessLogs ADD COLUMN IF NOT EXISTS RelatedEventId INTEGER NULL;
ALTER TABLE AccessLogs ADD COLUMN IF NOT EXISTS IsSimulated BOOLEAN NOT NULL DEFAULT FALSE;
ALTER TABLE Cameras ADD COLUMN IF NOT EXISTS AssociatedAccessPointId VARCHAR(100) NOT NULL DEFAULT '';
ALTER TABLE Cameras ADD COLUMN IF NOT EXISTS DoorControllerId VARCHAR(100) NOT NULL DEFAULT '';
ALTER TABLE Cameras ADD COLUMN IF NOT EXISTS RestrictedAreaId INTEGER NULL;
ALTER TABLE Cameras ADD COLUMN IF NOT EXISTS SourceCredential TEXT NOT NULL DEFAULT '';
ALTER TABLE AccessLogs ADD COLUMN IF NOT EXISTS SnapshotFile VARCHAR(255) NULL;
ALTER TABLE AccessCorrelations ADD COLUMN IF NOT EXISTS VisitorId INTEGER NULL;
ALTER TABLE UnknownPersons ADD COLUMN IF NOT EXISTS CameraId VARCHAR(100) NOT NULL DEFAULT '';
ALTER TABLE UnknownPersons ADD COLUMN IF NOT EXISTS Status VARCHAR(20) NOT NULL DEFAULT 'New';
ALTER TABLE UnknownPersons ADD COLUMN IF NOT EXISTS Note VARCHAR(500) NOT NULL DEFAULT '';
ALTER TABLE UnknownPersons ADD COLUMN IF NOT EXISTS ReviewedBy VARCHAR(100) NULL;
ALTER TABLE UnknownPersons ADD COLUMN IF NOT EXISTS ReviewedUtc TIMESTAMP WITH TIME ZONE NULL;
ALTER TABLE UnknownPersons ADD COLUMN IF NOT EXISTS EnrolledPersonId INTEGER NULL;
ALTER TABLE AccessLogs ADD COLUMN IF NOT EXISTS EvidenceExpiredUtc TIMESTAMP WITH TIME ZONE NULL;
ALTER TABLE UnknownPersons ADD COLUMN IF NOT EXISTS EvidenceExpiredUtc TIMESTAMP WITH TIME ZONE NULL;
ALTER TABLE PlateEvents ADD COLUMN IF NOT EXISTS EvidenceExpiredUtc TIMESTAMP WITH TIME ZONE NULL;
ALTER TABLE Alerts ADD COLUMN IF NOT EXISTS PlateEventId INTEGER NULL;
ALTER TABLE Visitors ADD COLUMN IF NOT EXISTS PassCode VARCHAR(80) NOT NULL DEFAULT '';
ALTER TABLE Visitors ADD COLUMN IF NOT EXISTS PassType VARCHAR(20) NOT NULL DEFAULT 'Barcode';
ALTER TABLE Visitors ADD COLUMN IF NOT EXISTS PassStatus VARCHAR(30) NOT NULL DEFAULT 'Not Issued';
ALTER TABLE Visitors ADD COLUMN IF NOT EXISTS ApprovalStatus VARCHAR(20) NOT NULL DEFAULT 'Pending';
ALTER TABLE Visitors ADD COLUMN IF NOT EXISTS HostPersonId INTEGER NULL;
ALTER TABLE Visitors ADD COLUMN IF NOT EXISTS HostRegistrationNo VARCHAR(100) NOT NULL DEFAULT '';
ALTER TABLE Visitors ADD COLUMN IF NOT EXISTS AllowedArea VARCHAR(255) NOT NULL DEFAULT '';
ALTER TABLE Visitors ADD COLUMN IF NOT EXISTS ValidFromUtc TIMESTAMPTZ NULL;
ALTER TABLE Visitors ADD COLUMN IF NOT EXISTS ApprovedBy VARCHAR(100) NOT NULL DEFAULT '';
ALTER TABLE Visitors ADD COLUMN IF NOT EXISTS ApprovedUtc TIMESTAMPTZ NULL;
ALTER TABLE Visitors ADD COLUMN IF NOT EXISTS RejectedBy VARCHAR(100) NOT NULL DEFAULT '';
ALTER TABLE Visitors ADD COLUMN IF NOT EXISTS RejectedUtc TIMESTAMPTZ NULL;
ALTER TABLE Visitors ADD COLUMN IF NOT EXISTS RevokedBy VARCHAR(100) NOT NULL DEFAULT '';
ALTER TABLE Visitors ADD COLUMN IF NOT EXISTS RevokedUtc TIMESTAMPTZ NULL;
ALTER TABLE Visitors ADD COLUMN IF NOT EXISTS DecisionNote VARCHAR(1000) NOT NULL DEFAULT '';
ALTER TABLE Visitors ADD COLUMN IF NOT EXISTS Version INTEGER NOT NULL DEFAULT 1;
UPDATE Visitors SET
    ApprovalStatus = CASE WHEN ApprovalStatus = '' OR ApprovalStatus = 'Pending' THEN 'Approved' ELSE ApprovalStatus END,
    PassStatus = CASE WHEN PassStatus = '' OR PassStatus = 'Not Issued' THEN
        CASE Status WHEN 'Checked In' THEN 'Active' WHEN 'Checked Out' THEN 'Completed' ELSE 'Issued' END
        ELSE PassStatus END,
    AllowedArea = CASE WHEN AllowedArea = '' THEN Destination ELSE AllowedArea END,
    ValidFromUtc = COALESCE(ValidFromUtc, CheckInUtc, ExpectedAtUtc, CreatedUtc),
    PassCode = CASE WHEN PassCode = '' THEN 'LEGACY-' || PassId ELSE PassCode END,
    DecisionNote = 'Migrated from legacy visitor ledger.'
WHERE PassCode = '' AND DecisionNote = '';
CREATE UNIQUE INDEX IF NOT EXISTS UX_Visitors_PassCode
    ON Visitors(PassCode) WHERE PassCode <> '';
-- SEC-1 3b: evidence downloads look their owner records up by file name.
CREATE INDEX IF NOT EXISTS IX_AccessLogs_SnapshotFile ON AccessLogs(SnapshotFile);
CREATE INDEX IF NOT EXISTS IX_AccessLogs_ClipFile ON AccessLogs(ClipFile);
CREATE INDEX IF NOT EXISTS IX_UnknownPersons_BestSnapshotFile ON UnknownPersons(BestSnapshotFile);
CREATE INDEX IF NOT EXISTS IX_PlateEvents_CropFile ON PlateEvents(CropFile);
CREATE INDEX IF NOT EXISTS IX_PlateEvents_ClipFile ON PlateEvents(ClipFile);
CREATE INDEX IF NOT EXISTS IX_AccessLogs_PersonId_CameraId ON AccessLogs(PersonId, CameraId);
ALTER TABLE NotificationLog ADD COLUMN IF NOT EXISTS Recipients TEXT NOT NULL DEFAULT '';
ALTER TABLE NotificationLog ADD COLUMN IF NOT EXISTS Body TEXT NOT NULL DEFAULT '';
ALTER TABLE NotificationLog ADD COLUMN IF NOT EXISTS AttemptCount INTEGER NOT NULL DEFAULT 0;
ALTER TABLE NotificationLog ADD COLUMN IF NOT EXISTS NextAttemptUtc TIMESTAMPTZ NULL;
ALTER TABLE NotificationLog ADD COLUMN IF NOT EXISTS IdempotencyKey VARCHAR(64) NOT NULL DEFAULT '';
ALTER TABLE NotificationLog ADD COLUMN IF NOT EXISTS LeaseOwner VARCHAR(200) NULL;
ALTER TABLE NotificationLog ADD COLUMN IF NOT EXISTS LeaseExpiresUtc TIMESTAMPTZ NULL;
ALTER TABLE NotificationLog ADD COLUMN IF NOT EXISTS LastAttemptUtc TIMESTAMPTZ NULL;
ALTER TABLE NotificationLog ADD COLUMN IF NOT EXISTS FailureKind VARCHAR(30) NULL;
ALTER TABLE NotificationLog ADD COLUMN IF NOT EXISTS CompletedUtc TIMESTAMPTZ NULL;
CREATE TABLE IF NOT EXISTS NotificationDeliveryAttempts (
    Id SERIAL PRIMARY KEY,
    NotificationId INTEGER NOT NULL,
    AttemptNumber INTEGER NOT NULL,
    StartedUtc TIMESTAMPTZ NOT NULL,
    CompletedUtc TIMESTAMPTZ NOT NULL,
    WorkerId VARCHAR(200) NOT NULL,
    Outcome VARCHAR(30) NOT NULL,
    FailureKind VARCHAR(30) NULL,
    Error TEXT NULL,
    LeaseRecovered BOOLEAN NOT NULL DEFAULT FALSE);
CREATE INDEX IF NOT EXISTS IX_NotificationLog_Claim
    ON NotificationLog(Status, NextAttemptUtc, LeaseExpiresUtc, Id);
CREATE INDEX IF NOT EXISTS IX_NotificationLog_Idempotency
    ON NotificationLog(IdempotencyKey, TimestampUtc DESC);
CREATE INDEX IF NOT EXISTS IX_NotificationAttempts_Notification
    ON NotificationDeliveryAttempts(NotificationId, Id DESC);
ALTER TABLE DeviceHealth ADD COLUMN IF NOT EXISTS ReconnectCount INTEGER NULL;
ALTER TABLE DeviceHealth ADD COLUMN IF NOT EXISTS EmptyReads INTEGER NULL;
ALTER TABLE DeviceHealth ADD COLUMN IF NOT EXISTS Details VARCHAR(300) NULL;
ALTER TABLE DeviceHealth ADD COLUMN IF NOT EXISTS LastFrameUtc TIMESTAMP WITH TIME ZONE NULL;

-- Secondary indexes (audit F8) - mirror of the SQLite implementation.
CREATE INDEX IF NOT EXISTS IX_AccessLogs_TimestampUtc ON AccessLogs(TimestampUtc);
CREATE INDEX IF NOT EXISTS IX_AccessLogs_PersonId ON AccessLogs(PersonId);
CREATE INDEX IF NOT EXISTS IX_PlateEvents_TimestampUtc ON PlateEvents(TimestampUtc);
CREATE INDEX IF NOT EXISTS IX_FaceEmbeddings_ProfileId ON FaceEmbeddings(ProfileId);
CREATE INDEX IF NOT EXISTS IX_WatchlistEntries_PersonId ON WatchlistEntries(PersonId);
";

    public PostgreSqlFaceDatabase(ILogger<PostgreSqlFaceDatabase> logger, string connectionString)
    {
        _logger = logger;
        _connectionString = connectionString;

        try
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();

            using var cmd = conn.CreateCommand();
            cmd.CommandText = SchemaSql + ObservationAlertStore.PostgreSqlSchema + ObservationAlertRecoveryStore.PostgreSqlSchema + RecognitionObservationStore.PostgreSqlSchema + FaceTemplateSourceStore.PostgreSqlSchema + GalleryScanStateStore.PostgreSqlSchema + PlateObservationStore.PostgreSqlSchema + AlertPlateEventBackfillSql;
            cmd.ExecuteNonQuery();

            IsAvailable = true;
            SeedInitialData(conn);
            _logger.LogInformation("CampusGuard PostgreSQL database successfully connected and initialized.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to connect to PostgreSQL Database.");
            IsAvailable = false;
        }
    }

    private void SeedInitialData(NpgsqlConnection conn)
    {
        lock (_sync)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM AI_Models;";
            long count = Convert.ToInt64(cmd.ExecuteScalar());

            if (count == 0)
            {
                using var insert = conn.CreateCommand();
                insert.CommandText = @"
INSERT INTO AI_Models (Name, Type, Version, Dimension, AcceptThreshold, ReviewThreshold, IsActive, CreatedUtc)
VALUES ('SFace-2021dec', 'Face', '1.0', 512, 0.70, 0.60, TRUE, CURRENT_TIMESTAMP);";
                insert.ExecuteNonQuery();
            }

            cmd.CommandText = "SELECT COUNT(*) FROM Watchlists;";
            count = Convert.ToInt64(cmd.ExecuteScalar());

            if (count == 0)
            {
                using var insert = conn.CreateCommand();
                insert.CommandText = @"
INSERT INTO Watchlists (Name, AlertLevel, CreatedUtc) VALUES ('VIP', 'Low', CURRENT_TIMESTAMP);
INSERT INTO Watchlists (Name, AlertLevel, CreatedUtc) VALUES ('Blacklist', 'High', CURRENT_TIMESTAMP);";
                insert.ExecuteNonQuery();
            }

            cmd.CommandText = "SELECT COUNT(*) FROM Persons;";
            count = Convert.ToInt64(cmd.ExecuteScalar());

            if (count == 0)
            {
                using var transaction = conn.BeginTransaction();
                try
                {
                    // 1. Insert Persons
                    using var insertPerson = conn.CreateCommand();
                    insertPerson.CommandText = @"
INSERT INTO Persons (RegistrationNo, Name, PersonType, CampusId, DepartmentId, Status, ValidFrom, ValidTo, CreatedUtc)
VALUES 
('CG-2026-0082', 'Khan Bhai', 'Student', 1, 2, 'Active', @from, @to, CURRENT_TIMESTAMP),
('CG-2026-0045', 'Dr Naqeeb', 'Faculty', 1, 1, 'Active', @from, @to, CURRENT_TIMESTAMP),
('CG-2026-0999', 'Suspect X', 'Visitor', 1, 0, 'Active', @from, @toShort, CURRENT_TIMESTAMP);";
                    insertPerson.Parameters.AddWithValue("from", DateTime.UtcNow);
                    insertPerson.Parameters.AddWithValue("to", DateTime.UtcNow.AddYears(5));
                    insertPerson.Parameters.AddWithValue("toShort", DateTime.UtcNow.AddDays(1));
                    insertPerson.ExecuteNonQuery();

                    // 2. Insert Face Profiles & Embeddings for each (dummy arrays)
                    for (int personId = 1; personId <= 3; personId++)
                    {
                        using var insertProfile = conn.CreateCommand();
                        insertProfile.CommandText = @"
INSERT INTO FaceProfiles (PersonId, EnrollQualityScore, IsDefault, CreatedUtc)
VALUES (@pid, 0.92, TRUE, CURRENT_TIMESTAMP) RETURNING Id;";
                        insertProfile.Parameters.AddWithValue("pid", personId);
                        int profileId = Convert.ToInt32(insertProfile.ExecuteScalar());

                        // 512-dim dummy embedding filled with random values
                        float[] dummyEmb = new float[512];
                        var rand = new Random();
                        for (int k = 0; k < 512; k++) dummyEmb[k] = (float)rand.NextDouble();
                        // normalize
                        double sum = 0;
                        for (int k = 0; k < 512; k++) sum += dummyEmb[k] * dummyEmb[k];
                        double norm = Math.Sqrt(sum);
                        for (int k = 0; k < 512; k++) dummyEmb[k] = (float)(dummyEmb[k] / norm);

                        using var insertEmb = conn.CreateCommand();
                        insertEmb.CommandText = @"
INSERT INTO FaceEmbeddings (ProfileId, ModelId, SourceFile, FileSha256, Embedding, CreatedUtc)
VALUES (@profId, 1, 'seed_photo.jpg', 'd7a8f9b0c1d2e3f4g5h6', @emb, CURRENT_TIMESTAMP);";
                        insertEmb.Parameters.AddWithValue("profId", profileId);
                        insertEmb.Parameters.AddWithValue("emb", ToBytes(dummyEmb));
                        insertEmb.ExecuteNonQuery();
                    }

                    // 3. Add Suspect X to Blacklist Watchlist (WatchlistId = 2)
                    using var insertWatch = conn.CreateCommand();
                    insertWatch.CommandText = @"
INSERT INTO WatchlistEntries (WatchlistId, PersonId, Notes)
VALUES (2, 3, 'Blacklisted suspect detected by security team');";
                    insertWatch.ExecuteNonQuery();

                    transaction.Commit();
                }
                catch (Exception)
                {
                    transaction.Rollback();
                    throw;
                }
            }
        }
    }

    // --- Persons API ---

    public IEnumerable<Person> GetPersons()
    {
        var list = new List<Person>();
        if (!IsAvailable) return list;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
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
                    ValidFrom = reader.GetDateTime(7),
                    ValidTo = reader.GetDateTime(8),
                    CreatedUtc = reader.GetDateTime(9)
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
        if (!IsAvailable) return list;

        string token = (query ?? string.Empty).Trim();
        if (token.Length == 0) return list;

        int safeLimit = Math.Clamp(limit, 1, 50);
        int[]? allowedIds = allowedPersonIds?
            .Distinct()
            .ToArray();

        if (allowedIds is { Length: 0 }) return list;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();

            using var cmd = conn.CreateCommand();
            var scopeParameters = new List<string>();

            if (allowedIds != null)
            {
                for (int index = 0; index < allowedIds.Length; index++)
                {
                    string parameterName = $"scope{index}";
                    scopeParameters.Add($"@{parameterName}");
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
    POSITION(LOWER(@query) IN LOWER(Name)) > 0
    OR POSITION(LOWER(@query) IN LOWER(RegistrationNo)) > 0
    OR POSITION(@query IN CAST(Id AS TEXT)) > 0
){scopeClause}
ORDER BY
    CASE
        WHEN LOWER(RegistrationNo) = LOWER(@query) THEN 0
        WHEN LOWER(Name) = LOWER(@query) THEN 1
        WHEN CAST(Id AS TEXT) = @query THEN 2
        WHEN LEFT(LOWER(RegistrationNo), LENGTH(@query)) = LOWER(@query) THEN 3
        WHEN LEFT(LOWER(Name), LENGTH(@query)) = LOWER(@query) THEN 4
        WHEN LEFT(CAST(Id AS TEXT), LENGTH(@query)) = @query THEN 5
        ELSE 6
    END,
    LOWER(Name),
    LOWER(RegistrationNo),
    Id
LIMIT @limit;";

            cmd.Parameters.AddWithValue("query", token);
            cmd.Parameters.AddWithValue("limit", safeLimit);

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
                    ValidFrom = reader.GetDateTime(7),
                    ValidTo = reader.GetDateTime(8),
                    CreatedUtc = reader.GetDateTime(9)
                });
            }
        }

        return list;
    }

    public int CountPersons(
        string query,
        IReadOnlyCollection<int>? allowedPersonIds = null)
    {
        if (!IsAvailable) return 0;

        string token = (query ?? string.Empty).Trim();
        if (token.Length == 0) return 0;

        int[]? allowedIds = allowedPersonIds?
            .Distinct()
            .ToArray();

        if (allowedIds is { Length: 0 }) return 0;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();

            using var cmd = conn.CreateCommand();
            var scopeParameters = new List<string>();

            if (allowedIds != null)
            {
                for (int index = 0; index < allowedIds.Length; index++)
                {
                    string parameterName = $"scope{index}";
                    scopeParameters.Add($"@{parameterName}");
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
    POSITION(LOWER(@query) IN LOWER(Name)) > 0
    OR POSITION(LOWER(@query) IN LOWER(RegistrationNo)) > 0
    OR POSITION(@query IN CAST(Id AS TEXT)) > 0
){scopeClause};";

            cmd.Parameters.AddWithValue("query", token);

            return Convert.ToInt32(cmd.ExecuteScalar());
        }
    }

    public PersonPageResult GetPersonsPage(PersonPageRequest request)
    {
        if (!IsAvailable) return PersonPageResult.Empty;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            return PersonPageStore.GetPage(conn, request, postgres: true);
        }
    }

    public IReadOnlyList<PersonTypeTally> GetPersonTallies(
        string? search,
        DateTime nowUtc,
        IReadOnlyCollection<int>? allowedPersonIds = null)
    {
        if (!IsAvailable) return Array.Empty<PersonTypeTally>();

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            return PersonPageStore.GetTallies(conn, search, nowUtc, allowedPersonIds, postgres: true);
        }
    }

    public IReadOnlyList<AccessLog> GetRecentAccessLogsForPerson(
        int personId,
        string eventClassification,
        int limit)
    {
        if (!IsAvailable) return Array.Empty<AccessLog>();

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            return PersonPageStore.GetRecentForPerson(conn, personId, eventClassification, limit, postgres: true);
        }
    }

    public Person? GetPersonById(int id)
    {
        if (!IsAvailable) return null;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT Id, RegistrationNo, Name, PersonType, CampusId, DepartmentId, Status, ValidFrom, ValidTo, CreatedUtc FROM Persons WHERE Id = @id;";
            cmd.Parameters.AddWithValue("id", id);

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
                    ValidFrom = reader.GetDateTime(7),
                    ValidTo = reader.GetDateTime(8),
                    CreatedUtc = reader.GetDateTime(9)
                };
            }
        }
        return null;
    }

    public int SavePerson(Person person)
    {
        if (!IsAvailable) return -1;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();

            if (person.Id <= 0)
            {
                cmd.CommandText = @"
INSERT INTO Persons (RegistrationNo, Name, PersonType, CampusId, DepartmentId, Status, ValidFrom, ValidTo, CreatedUtc)
VALUES (@regNo, @name, @type, @campus, @dept, @status, @from, @to, @created)
RETURNING Id;";
            }
            else
            {
                cmd.CommandText = @"
UPDATE Persons SET 
    RegistrationNo = @regNo, Name = @name, PersonType = @type, 
    CampusId = @campus, DepartmentId = @dept, Status = @status, 
    ValidFrom = @from, ValidTo = @to
WHERE Id = @id
RETURNING Id;";
                cmd.Parameters.AddWithValue("id", person.Id);
            }

            cmd.Parameters.AddWithValue("regNo", person.RegistrationNo);
            cmd.Parameters.AddWithValue("name", person.Name);
            cmd.Parameters.AddWithValue("type", person.PersonType);
            cmd.Parameters.AddWithValue("campus", person.CampusId);
            cmd.Parameters.AddWithValue("dept", person.DepartmentId);
            cmd.Parameters.AddWithValue("status", person.Status);
            cmd.Parameters.AddWithValue("from", person.ValidFrom);
            cmd.Parameters.AddWithValue("to", person.ValidTo);
            cmd.Parameters.AddWithValue("created", person.CreatedUtc);

            return Convert.ToInt32(cmd.ExecuteScalar());
        }
    }

    public void DeletePerson(int id)
    {
        if (!IsAvailable) return;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM Persons WHERE Id = @id;";
            cmd.Parameters.AddWithValue("id", id);
            cmd.ExecuteNonQuery();
        }
    }

    // --- REC-1 R2: template origins (SQL shared in FaceTemplateSourceStore) ---

    public int SaveFaceTemplateSource(FaceTemplateSource source)
    {
        if (!IsAvailable) return -1;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            return FaceTemplateSourceStore.Save(conn, source, postgres: true);
        }
    }

    public IReadOnlyList<FaceTemplateSource> GetFaceTemplateSources(int personId, bool includeRemoved = false)
    {
        if (!IsAvailable) return Array.Empty<FaceTemplateSource>();

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            return FaceTemplateSourceStore.GetForPerson(conn, personId, includeRemoved);
        }
    }

    public FaceTemplateSource? GetFaceTemplateSourceById(int id)
    {
        if (!IsAvailable) return null;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            return FaceTemplateSourceStore.GetById(conn, id);
        }
    }

    public bool MarkFaceTemplateSourceRemoved(int id, string removedBy, string reason, DateTime removedUtc)
    {
        if (!IsAvailable) return false;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            return FaceTemplateSourceStore.MarkRemoved(conn, id, removedBy, reason, removedUtc, postgres: true);
        }
    }

    public bool SaveGalleryScanState(GalleryScanState state)
    {
        if (!IsAvailable) return false;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            return GalleryScanStateStore.Save(conn, state, postgres: true);
        }
    }

    public GalleryScanState? GetGalleryScanState()
    {
        if (!IsAvailable) return null;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            return GalleryScanStateStore.Get(conn);
        }
    }

    // --- Face Profiles & Embeddings API ---

    public IEnumerable<FaceProfile> GetFaceProfiles(int personId)
    {
        var list = new List<FaceProfile>();
        if (!IsAvailable) return list;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT Id, PersonId, EnrollQualityScore, IsDefault, CreatedUtc FROM FaceProfiles WHERE PersonId = @pid;";
            cmd.Parameters.AddWithValue("pid", personId);

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new FaceProfile
                {
                    Id = reader.GetInt32(0),
                    PersonId = reader.GetInt32(1),
                    EnrollQualityScore = reader.GetDouble(2),
                    IsDefault = reader.GetBoolean(3),
                    CreatedUtc = reader.GetDateTime(4)
                });
            }
        }
        return list;
    }

    public int SaveFaceProfile(FaceProfile profile)
    {
        if (!IsAvailable) return -1;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
INSERT INTO FaceProfiles (PersonId, EnrollQualityScore, IsDefault, CreatedUtc)
VALUES (@pid, @qual, @def, @created)
RETURNING Id;";
            cmd.Parameters.AddWithValue("pid", profile.PersonId);
            cmd.Parameters.AddWithValue("qual", profile.EnrollQualityScore);
            cmd.Parameters.AddWithValue("def", profile.IsDefault);
            cmd.Parameters.AddWithValue("created", profile.CreatedUtc);

            return Convert.ToInt32(cmd.ExecuteScalar());
        }
    }

    public int SaveFaceEmbedding(FaceEmbedding embedding)
    {
        if (!IsAvailable) return -1;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
INSERT INTO FaceEmbeddings (ProfileId, ModelId, SourceFile, FileSha256, Embedding, CreatedUtc)
VALUES (@profId, @modId, @file, @sha, @emb, @created)
RETURNING Id;";
            cmd.Parameters.AddWithValue("profId", embedding.ProfileId);
            cmd.Parameters.AddWithValue("modId", embedding.ModelId);
            cmd.Parameters.AddWithValue("file", embedding.SourceFile);
            cmd.Parameters.AddWithValue("sha", embedding.FileSha256);
            cmd.Parameters.AddWithValue("emb", ToBytes(embedding.Embedding));
            cmd.Parameters.AddWithValue("created", embedding.CreatedUtc);

            return Convert.ToInt32(cmd.ExecuteScalar());
        }
    }

    public IEnumerable<FaceEmbedding> LoadActiveEmbeddings()
    {
        var list = new List<FaceEmbedding>();
        if (!IsAvailable) return list;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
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
                    CreatedUtc = reader.GetDateTime(6)
                });
            }
        }
        return list;
    }

    public int CountActiveEmbeddings()
    {
        if (!IsAvailable) return 0;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM FaceEmbeddings;";
            return Convert.ToInt32(cmd.ExecuteScalar() ?? 0);
        }
    }


    // --- Access Logs API ---

    public void CorrelateAccessEvent(int accessLogId, int? relatedEventId, string? verificationLevel, string? decision)
    {
        if (!IsAvailable) return;

        var sets = new List<string>();
        if (relatedEventId.HasValue) sets.Add("RelatedEventId = @rel");
        if (!string.IsNullOrWhiteSpace(verificationLevel)) sets.Add("VerificationLevel = @ver");
        if (!string.IsNullOrWhiteSpace(decision)) sets.Add("Decision = @dec");
        if (sets.Count == 0) return;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"UPDATE AccessLogs SET {string.Join(", ", sets)} WHERE Id = @id;";
            cmd.Parameters.AddWithValue("id", accessLogId);
            if (relatedEventId.HasValue) cmd.Parameters.AddWithValue("rel", relatedEventId.Value);
            if (!string.IsNullOrWhiteSpace(verificationLevel)) cmd.Parameters.AddWithValue("ver", verificationLevel);
            if (!string.IsNullOrWhiteSpace(decision)) cmd.Parameters.AddWithValue("dec", decision);
            cmd.ExecuteNonQuery();
        }
    }

    public IEnumerable<AccessLog> GetRecentAccessLogs(int limit, bool includeSimulated = false)
    {
        var list = new List<AccessLog>();
        if (!IsAvailable) return list;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            // P7b: simulated/test rows excluded unless explicitly requested.
            string simulatedFilter = includeSimulated ? "" : " WHERE IsSimulated = FALSE";
            cmd.CommandText = $@"
SELECT Id, TimestampUtc, PersonId, UnknownPersonId, CameraId, Similarity, IsMatch, Direction, LivenessVerified, LivenessScore, Decision, Category, ClipFile, EventClassification, VerificationLevel, RelatedEventId, IsSimulated, SnapshotFile, EvidenceExpiredUtc
FROM AccessLogs{simulatedFilter} ORDER BY Id DESC LIMIT @limit;";
            cmd.Parameters.AddWithValue("limit", limit);

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new AccessLog
                {
                    Id = reader.GetInt32(0),
                    TimestampUtc = reader.GetDateTime(1),
                    PersonId = reader.IsDBNull(2) ? null : reader.GetInt32(2),
                    UnknownPersonId = reader.IsDBNull(3) ? null : reader.GetInt32(3),
                    CameraId = reader.GetString(4),
                    Similarity = reader.GetDouble(5),
                    IsMatch = reader.GetBoolean(6),
                    Direction = reader.GetString(7),
                    LivenessVerified = reader.GetBoolean(8),
                    LivenessScore = reader.IsDBNull(9) ? null : reader.GetDouble(9),
                    Decision = reader.GetString(10),
                    Category = reader.GetString(11),
                    ClipFile = reader.IsDBNull(12) ? null : reader.GetString(12),
                    EventClassification = reader.GetString(13),
                    VerificationLevel = reader.GetString(14),
                    RelatedEventId = reader.IsDBNull(15) ? null : reader.GetInt32(15),
                    IsSimulated = reader.GetBoolean(16),
                    SnapshotFile = reader.IsDBNull(17) ? null : reader.GetString(17), EvidenceExpiredUtc = reader.IsDBNull(18) ? null : reader.GetDateTime(18)
                });
            }
        }
        return list;
    }

    public AccessLog? GetAccessLogById(int id)
    {
        if (!IsAvailable || id <= 0) return null;
        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString); conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"SELECT Id, TimestampUtc, PersonId, UnknownPersonId, CameraId, Similarity, IsMatch, Direction, LivenessVerified, LivenessScore, Decision, Category, ClipFile, EventClassification, VerificationLevel, RelatedEventId, IsSimulated, SnapshotFile, EvidenceExpiredUtc FROM AccessLogs WHERE Id=@id;";
            cmd.Parameters.AddWithValue("id", id);
            using var r = cmd.ExecuteReader();
            return r.Read() ? ReadAccessLog(r) : null;
        }
    }

    // SEC-1 retention: a plate alert names its plate event, so an incident
    // linked to the alert holds the crop and clip. Older rows get it from the
    // receipts table; idempotent (only rows still NULL are touched).
    private const string AlertPlateEventBackfillSql = @"
UPDATE Alerts a SET PlateEventId = r.PlateEventId FROM PlateObservationReceipts r
WHERE r.AlertId = a.Id AND a.PlateEventId IS NULL;
";

    private static AccessLog ReadAccessLog(Npgsql.NpgsqlDataReader r) => new()
    {
        Id=r.GetInt32(0), TimestampUtc=r.GetDateTime(1), PersonId=r.IsDBNull(2)?null:r.GetInt32(2), UnknownPersonId=r.IsDBNull(3)?null:r.GetInt32(3), CameraId=r.GetString(4), Similarity=r.GetDouble(5), IsMatch=r.GetBoolean(6), Direction=r.GetString(7), LivenessVerified=r.GetBoolean(8), LivenessScore=r.IsDBNull(9)?null:r.GetDouble(9), Decision=r.GetString(10), Category=r.GetString(11), ClipFile=r.IsDBNull(12)?null:r.GetString(12), EventClassification=r.GetString(13), VerificationLevel=r.GetString(14), RelatedEventId=r.IsDBNull(15)?null:r.GetInt32(15), IsSimulated=r.GetBoolean(16), SnapshotFile=r.IsDBNull(17)?null:r.GetString(17), EvidenceExpiredUtc=r.IsDBNull(18)?null:r.GetDateTime(18)
    };

    public IEnumerable<AccessLog> GetAccessLogsInRange(DateTime fromUtc, DateTime toUtc, bool includeSimulated = false)
    {
        var list = new List<AccessLog>();
        if (!IsAvailable) return list;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            // P7b: simulated/test rows excluded unless explicitly requested.
            string simulatedFilter = includeSimulated ? "" : " AND IsSimulated = FALSE";
            cmd.CommandText = $@"
SELECT Id, TimestampUtc, PersonId, UnknownPersonId, CameraId, Similarity, IsMatch, Direction, LivenessVerified, LivenessScore, Decision, Category, ClipFile, EventClassification, VerificationLevel, RelatedEventId, IsSimulated, SnapshotFile, EvidenceExpiredUtc
FROM AccessLogs WHERE TimestampUtc >= @from AND TimestampUtc < @to{simulatedFilter} ORDER BY Id DESC;";
            cmd.Parameters.AddWithValue("from", fromUtc);
            cmd.Parameters.AddWithValue("to", toUtc);

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new AccessLog
                {
                    Id = reader.GetInt32(0),
                    TimestampUtc = reader.GetDateTime(1),
                    PersonId = reader.IsDBNull(2) ? null : reader.GetInt32(2),
                    UnknownPersonId = reader.IsDBNull(3) ? null : reader.GetInt32(3),
                    CameraId = reader.GetString(4),
                    Similarity = reader.GetDouble(5),
                    IsMatch = reader.GetBoolean(6),
                    Direction = reader.GetString(7),
                    LivenessVerified = reader.GetBoolean(8),
                    LivenessScore = reader.IsDBNull(9) ? null : reader.GetDouble(9),
                    Decision = reader.GetString(10),
                    Category = reader.GetString(11),
                    ClipFile = reader.IsDBNull(12) ? null : reader.GetString(12),
                    EventClassification = reader.GetString(13),
                    VerificationLevel = reader.GetString(14),
                    RelatedEventId = reader.IsDBNull(15) ? null : reader.GetInt32(15),
                    IsSimulated = reader.GetBoolean(16),
                    SnapshotFile = reader.IsDBNull(17) ? null : reader.GetString(17), EvidenceExpiredUtc = reader.IsDBNull(18) ? null : reader.GetDateTime(18)
                });
            }
        }
        return list;
    }

    public IEnumerable<PlateEvent> GetPlateEventsInRange(DateTime fromUtc, DateTime toUtc)
    {
        var list = new List<PlateEvent>();
        if (!IsAvailable) return list;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
SELECT Id, TimestampUtc, PlateText, CameraId, Score, Category, Decision, Direction, ClipFile, ObservationSource, CropFile, CropStatus, EvidenceExpiredUtc
FROM PlateEvents WHERE TimestampUtc >= @from AND TimestampUtc < @to ORDER BY Id DESC;";
            cmd.Parameters.AddWithValue("from", fromUtc);
            cmd.Parameters.AddWithValue("to", toUtc);

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new PlateEvent
                {
                    Id = reader.GetInt32(0),
                    TimestampUtc = reader.GetDateTime(1),
                    PlateText = reader.GetString(2),
                    CameraId = reader.GetString(3),
                    Score = reader.GetDouble(4),
                    Category = reader.GetString(5),
                    Decision = reader.GetString(6),
                    Direction = reader.GetString(7),
                    ClipFile = reader.IsDBNull(8) ? null : reader.GetString(8),
                    ObservationSource = reader.GetString(9), CropFile = reader.IsDBNull(10) ? null : reader.GetString(10), CropStatus = reader.GetString(11), EvidenceExpiredUtc = reader.IsDBNull(12) ? null : reader.GetDateTime(12)
                });
            }
        }
        return list;
    }

    public IEnumerable<PlateEvent> GetRecentPlateEvents(int limit)
    {
        var list = new List<PlateEvent>();
        if (!IsAvailable) return list;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
SELECT Id, TimestampUtc, PlateText, CameraId, Score, Category, Decision, Direction, ClipFile, ObservationSource, CropFile, CropStatus, EvidenceExpiredUtc
FROM PlateEvents ORDER BY Id DESC LIMIT @limit;";
            cmd.Parameters.AddWithValue("limit", limit);

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new PlateEvent
                {
                    Id = reader.GetInt32(0),
                    TimestampUtc = reader.GetDateTime(1),
                    PlateText = reader.GetString(2),
                    CameraId = reader.GetString(3),
                    Score = reader.GetDouble(4),
                    Category = reader.GetString(5),
                    Decision = reader.GetString(6),
                    Direction = reader.GetString(7),
                    ClipFile = reader.IsDBNull(8) ? null : reader.GetString(8),
                    ObservationSource = reader.GetString(9), CropFile = reader.IsDBNull(10) ? null : reader.GetString(10), CropStatus = reader.GetString(11), EvidenceExpiredUtc = reader.IsDBNull(12) ? null : reader.GetDateTime(12)
                });
            }
        }
        return list;
    }

    public PlateEvent? GetPlateEventById(int id)
    {
        if (!IsAvailable || id <= 0) return null;
        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString); conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"SELECT Id, TimestampUtc, PlateText, CameraId, Score, Category, Decision, Direction, ClipFile, ObservationSource, CropFile, CropStatus, EvidenceExpiredUtc FROM PlateEvents WHERE Id=@id;";
            cmd.Parameters.AddWithValue("id", id);
            using var r = cmd.ExecuteReader();
            if (!r.Read()) return null;
            return new PlateEvent { Id=r.GetInt32(0), TimestampUtc=r.GetDateTime(1), PlateText=r.GetString(2), CameraId=r.GetString(3), Score=r.GetDouble(4), Category=r.GetString(5), Decision=r.GetString(6), Direction=r.GetString(7), ClipFile=r.IsDBNull(8)?null:r.GetString(8), ObservationSource=r.GetString(9), CropFile=r.IsDBNull(10)?null:r.GetString(10), CropStatus=r.GetString(11), EvidenceExpiredUtc=r.IsDBNull(12)?null:r.GetDateTime(12) };
        }
    }

    public int SavePlateObservation(PlateObservation observation)
    {
        if (!IsAvailable) throw new IOException("Plate observation storage unavailable.");
        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString); conn.Open();
            using var tx = conn.BeginTransaction();
            int id = PlateObservationStore.Save(conn, tx, observation, true);
            tx.Commit();
            return id;
        }
    }

    public PlateObservationReceipt? GetPlateObservationReceipt(Guid observationId)
    {
        if (!IsAvailable) throw new IOException("Plate observation storage unavailable.");
        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString); conn.Open();
            return PlateObservationStore.Find(conn, observationId, true);
        }
    }

    public int SavePlateEvent(PlateEvent plateEvent)
    {
        if (!IsAvailable) return -1;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
INSERT INTO PlateEvents (TimestampUtc, PlateText, CameraId, Score, Category, Decision, Direction, ClipFile, ObservationSource, CropFile, CropStatus)
VALUES (@ts, @plate, @cam, @score, @cat, @dec, @dir, @clip, @source, @crop, @cropStatus)
RETURNING Id;";
            cmd.Parameters.AddWithValue("ts", plateEvent.TimestampUtc);
            cmd.Parameters.AddWithValue("plate", plateEvent.PlateText);
            cmd.Parameters.AddWithValue("cam", plateEvent.CameraId);
            cmd.Parameters.AddWithValue("score", plateEvent.Score);
            cmd.Parameters.AddWithValue("cat", plateEvent.Category);
            cmd.Parameters.AddWithValue("dec", plateEvent.Decision);
            cmd.Parameters.AddWithValue("dir", plateEvent.Direction);
            cmd.Parameters.AddWithValue("clip", (object?)plateEvent.ClipFile ?? DBNull.Value);

            cmd.Parameters.AddWithValue("source", plateEvent.ObservationSource ?? "");
            cmd.Parameters.AddWithValue("crop", (object?)plateEvent.CropFile ?? DBNull.Value);
            cmd.Parameters.AddWithValue("cropStatus", plateEvent.CropStatus);

            return Convert.ToInt32(cmd.ExecuteScalar());
        }
    }

    public RecognitionObservationSaveResult SaveRecognitionObservation(Guid eventId, AccessLog log, ObservationAlertIntent? intent, bool accessEligible)
    {
        if (!IsAvailable) throw new InvalidOperationException("Observation storage is unavailable.");
        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var tx = conn.BeginTransaction();
            var saved = RecognitionObservationStore.Save(conn, tx, eventId, log, intent, accessEligible, postgres: true);
            tx.Commit(); return saved;
        }
    }

    public AccessLog? GetRecognitionObservation(Guid eventId)
    {
        if (!IsAvailable) throw new InvalidOperationException("Observation storage is unavailable.");
        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            var id = RecognitionObservationStore.Find(conn, eventId, postgres: true);
            return id.HasValue ? GetAccessLogById(id.Value) : null;
        }
    }

    public bool IsRecognitionObservationHistorical(int accessLogId)
    {
        if (!IsAvailable) throw new InvalidOperationException("Observation storage is unavailable.");
        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            return RecognitionObservationStore.IsHistorical(conn, accessLogId);
        }
    }

    public IReadOnlyDictionary<int, bool> GetRecognitionObservationRevocations(IReadOnlyCollection<int> accessLogIds)
    {
        if (!IsAvailable) throw new InvalidOperationException("Observation storage is unavailable.");
        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            return RecognitionObservationStore.GetRevocations(conn, accessLogIds);
        }
    }

    public void RevokeRecognitionObservationAuthority(Guid eventId)
    {
        if (!IsAvailable) throw new InvalidOperationException("Observation storage is unavailable.");
        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            RecognitionObservationStore.Revoke(conn, eventId, postgres: true);
        }
    }

    public ObservationAlertWorkTicket SaveAccessLogWithAlertIntent(AccessLog log, ObservationAlertIntent intent)
    {
        intent.Validate(log);
        if (!IsAvailable) throw new InvalidOperationException("Observation admission storage is unavailable.");
        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var tx = conn.BeginTransaction();
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"
INSERT INTO AccessLogs (TimestampUtc, PersonId, UnknownPersonId, CameraId, Similarity, IsMatch, Direction, LivenessVerified, LivenessScore, Decision, Category, ClipFile, EventClassification, VerificationLevel, RelatedEventId, IsSimulated, SnapshotFile)
VALUES (@ts, @pid, @uid, @cam, @simil, @match, @dir, @live, @score, @dec, @cat, @clip, @cls, @ver, @rel, @sim, @snap)
RETURNING Id;";
            AddAccessLogParameters(cmd, log);
            int accessId = Convert.ToInt32(cmd.ExecuteScalar());
            var id = ObservationAlertRecoveryStore.Enqueue(conn, tx, intent with { AccessLogId = accessId }, postgres: true);
            tx.Commit();
            return new(accessId, id);
        }
    }

    public IReadOnlyList<Guid> GetDueObservationAlertWork(DateTime nowUtc, int limit = 25)
    {
        if (!IsAvailable) throw new InvalidOperationException("Observation admission storage is unavailable.");
        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            return ObservationAlertRecoveryStore.GetDue(conn, nowUtc, limit, postgres: true);
        }
    }

    public ObservationAlertWorkResult TryProcessObservationAlertWork(Guid id, TimeProvider clock, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (!IsAvailable) throw new InvalidOperationException("Observation admission storage is unavailable.");
        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var tx = conn.BeginTransaction();
            var result = ObservationAlertRecoveryStore.TryProcess(conn, tx, id, clock, token, postgres: true);
            token.ThrowIfCancellationRequested();
            tx.Commit();
            return result;
        }
    }

    public IReadOnlyList<ObservationAlertWork> GetObservationAlertWork(int limit = 100)
    {
        if (!IsAvailable) throw new InvalidOperationException("Observation admission storage is unavailable.");
        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            return ObservationAlertRecoveryStore.Inspect(conn, limit);
        }
    }

    public int SaveAccessLog(AccessLog log)
    {
        if (!IsAvailable) return -1;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
INSERT INTO AccessLogs (TimestampUtc, PersonId, UnknownPersonId, CameraId, Similarity, IsMatch, Direction, LivenessVerified, LivenessScore, Decision, Category, ClipFile, EventClassification, VerificationLevel, RelatedEventId, IsSimulated, SnapshotFile)
VALUES (@ts, @pid, @uid, @cam, @simil, @match, @dir, @live, @score, @dec, @cat, @clip, @cls, @ver, @rel, @sim, @snap)
RETURNING Id;";
            cmd.Parameters.AddWithValue("ts", log.TimestampUtc);
            cmd.Parameters.AddWithValue("pid", (object?)log.PersonId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("uid", (object?)log.UnknownPersonId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("cam", log.CameraId);
            cmd.Parameters.AddWithValue("simil", log.Similarity);
            cmd.Parameters.AddWithValue("match", log.IsMatch);
            cmd.Parameters.AddWithValue("dir", log.Direction);
            cmd.Parameters.AddWithValue("live", log.LivenessVerified);
            cmd.Parameters.AddWithValue("score", (object?)log.LivenessScore ?? DBNull.Value);
            cmd.Parameters.AddWithValue("dec", log.Decision);
            cmd.Parameters.AddWithValue("cat", log.Category);
            cmd.Parameters.AddWithValue("clip", (object?)log.ClipFile ?? DBNull.Value);
            cmd.Parameters.AddWithValue("cls", log.EventClassification);
            cmd.Parameters.AddWithValue("ver", log.VerificationLevel);
            cmd.Parameters.AddWithValue("rel", (object?)log.RelatedEventId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("sim", log.IsSimulated);
            cmd.Parameters.AddWithValue("snap", (object?)log.SnapshotFile ?? DBNull.Value);

            return Convert.ToInt32(cmd.ExecuteScalar());
        }
    }


    public AccessLogSaveResult SaveAccessLogWithCorrelation(
        AccessLog log, AccessCorrelation correlation)
    {
        if (!IsAvailable) return new(-1, false);
        if (string.IsNullOrWhiteSpace(correlation.ReplayKey))
            throw new ArgumentException("Correlation ReplayKey is required.", nameof(correlation));

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var tx = conn.BeginTransaction();

            // Serialize presentations of the same credential at the same
            // access point, including deliveries that straddle a replay-key
            // time-bucket boundary.
            using (var gate = conn.CreateCommand())
            {
                gate.Transaction = tx;
                gate.CommandText = "SELECT pg_advisory_xact_lock(hashtext(@key));";
                gate.Parameters.AddWithValue("key",
                    $"{correlation.CredentialReference}|{correlation.AccessPointId}|{log.Direction}|{log.IsSimulated}");
                gate.ExecuteNonQuery();
            }

            using (var recent = conn.CreateCommand())
            {
                recent.Transaction = tx;
                recent.CommandText = @"
SELECT c.AccessLogId
FROM AccessCorrelations c
JOIN AccessLogs a ON a.Id = c.AccessLogId
WHERE c.CredentialReference = @credential
  AND c.AccessPointId = @point
  AND a.Direction = @direction
  AND a.IsSimulated = @simulated
  AND c.StartedUtc >= @since
ORDER BY c.StartedUtc DESC LIMIT 1;";
                recent.Parameters.AddWithValue("credential", correlation.CredentialReference ?? "");
                recent.Parameters.AddWithValue("point", correlation.AccessPointId);
                recent.Parameters.AddWithValue("direction", log.Direction);
                recent.Parameters.AddWithValue("simulated", log.IsSimulated);
                recent.Parameters.AddWithValue("since", log.TimestampUtc.AddSeconds(-3));
                object? value = string.IsNullOrWhiteSpace(correlation.CredentialReference)
                    ? null
                    : recent.ExecuteScalar();
                if (value != null && value != DBNull.Value)
                {
                    tx.Commit();
                    return new(Convert.ToInt32(value), false);
                }
            }

            using (var existing = conn.CreateCommand())
            {
                existing.Transaction = tx;
                existing.CommandText = "SELECT AccessLogId FROM AccessCorrelations WHERE ReplayKey = @key LIMIT 1;";
                existing.Parameters.AddWithValue("key", correlation.ReplayKey);
                object? value = existing.ExecuteScalar();
                if (value != null && value != DBNull.Value)
                {
                    tx.Commit();
                    return new(Convert.ToInt32(value), false);
                }
            }

            int accessId;
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = @"
INSERT INTO AccessLogs (TimestampUtc, PersonId, UnknownPersonId, CameraId, Similarity, IsMatch, Direction, LivenessVerified, LivenessScore, Decision, Category, ClipFile, EventClassification, VerificationLevel, RelatedEventId, IsSimulated, SnapshotFile)
VALUES (@ts, @pid, @uid, @cam, @simil, @match, @dir, @live, @score, @dec, @cat, @clip, @cls, @ver, @rel, @sim, @snap)
RETURNING Id;";
                AddAccessLogParameters(cmd, log);
                accessId = Convert.ToInt32(cmd.ExecuteScalar());
            }

            using (var cmd = conn.CreateCommand())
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
(@access, @key, @credential, @person, @visitor, @point,
 @required, @state, @started, @expires, @completed,
 @observation, @facePerson, @faceCamera, @reason, @version,
 @controller, @doorState, @doorToken,
 @claimed, @doorCompleted, @doorError);";
                AddCorrelationParameters(cmd, accessId, correlation);
                cmd.ExecuteNonQuery();
            }

            tx.Commit();
            return new(accessId, true);
        }
    }

    public AccessCorrelation? GetAccessCorrelation(int accessLogId)
    {
        if (!IsAvailable || accessLogId <= 0) return null;
        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
SELECT AccessLogId, ReplayKey, CredentialReference, CredentialPersonId, VisitorId,
       AccessPointId, FaceVerificationRequired, State, StartedUtc, ExpiresUtc,
       CompletedUtc, FaceObservationId, FacePersonId, FaceCameraId, Reason,
       Version, DoorControllerId, DoorCommandState, DoorCommandToken,
       DoorCommandClaimedUtc, DoorCommandCompletedUtc, DoorCommandError
FROM AccessCorrelations WHERE AccessLogId = @id;";
            cmd.Parameters.AddWithValue("id", accessLogId);
            using var reader = cmd.ExecuteReader();
            return reader.Read() ? ReadCorrelation(reader) : null;
        }
    }

    public AccessCorrelation? GetAccessCorrelationByReplayKey(string replayKey)
    {
        if (!IsAvailable || string.IsNullOrWhiteSpace(replayKey)) return null;
        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
SELECT AccessLogId, ReplayKey, CredentialReference, CredentialPersonId, VisitorId,
       AccessPointId, FaceVerificationRequired, State, StartedUtc, ExpiresUtc,
       CompletedUtc, FaceObservationId, FacePersonId, FaceCameraId, Reason,
       Version, DoorControllerId, DoorCommandState, DoorCommandToken,
       DoorCommandClaimedUtc, DoorCommandCompletedUtc, DoorCommandError
FROM AccessCorrelations WHERE ReplayKey = @key LIMIT 1;";
            cmd.Parameters.AddWithValue("key", replayKey);
            using var reader = cmd.ExecuteReader();
            return reader.Read() ? ReadCorrelation(reader) : null;
        }
    }

    public bool TryFinalizeAccessCorrelation(
        int accessLogId, int observationId, int facePersonId, string faceCameraId,
        bool identitiesMatch, int expectedVersion, DateTime completedUtc, string reason)
    {
        if (!IsAvailable) return false;
        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var tx = conn.BeginTransaction();

            string identityPredicate = identitiesMatch
                ? "CredentialPersonId = @facePerson"
                : "CredentialPersonId IS NOT NULL AND CredentialPersonId <> @facePerson";
            string state = identitiesMatch ? "Granted" : "Denied";
            string decision = identitiesMatch ? "Grant" : "Reject";
            string verification = identitiesMatch ? "Correlated" : "Unverified";

            // Cross-process serialization: one face observation may be
            // consumed by at most one access transaction. Lock that
            // observation row before evaluating/finalizing the correlation.
            using (var observationLock = conn.CreateCommand())
            {
                observationLock.Transaction = tx;
                observationLock.CommandText = @"
SELECT Id FROM AccessLogs
WHERE Id = @observation
  AND EventClassification = 'Observation'
FOR UPDATE;";
                observationLock.Parameters.AddWithValue("observation", observationId);
                object? locked = observationLock.ExecuteScalar();
                if (locked == null || locked == DBNull.Value)
                {
                    tx.Rollback();
                    return false;
                }
            }

            using var correlation = conn.CreateCommand();
            correlation.Transaction = tx;
            correlation.CommandText = $@"
UPDATE AccessCorrelations
SET State = @state,
    CompletedUtc = @completed,
    FaceObservationId = @observation,
    FacePersonId = @facePerson,
    FaceCameraId = @faceCamera,
    Reason = @reason,
    Version = Version + 1,
    DoorCommandState = CASE WHEN @matched THEN DoorCommandState ELSE 'Skipped' END,
    DoorCommandError = CASE WHEN @matched THEN DoorCommandError ELSE @reason END
WHERE AccessLogId = @id
  AND State = 'AwaitingFace'
  AND Version = @version
  AND (ExpiresUtc IS NULL OR ExpiresUtc > @completed)
  AND {identityPredicate}
  AND NOT EXISTS (
      SELECT 1 FROM AccessCorrelations used
      WHERE used.FaceObservationId = @observation
  )
  AND EXISTS (
      SELECT 1
      FROM AccessLogs obs
      JOIN AccessLogs acc ON acc.Id = AccessCorrelations.AccessLogId
      JOIN Persons credentialPerson ON credentialPerson.Id = acc.PersonId
      JOIN Cameras cam ON LOWER(cam.Name) = LOWER(@faceCamera)
      WHERE obs.Id = @observation
        AND obs.EventClassification = 'Observation'
        AND NOT EXISTS (SELECT 1 FROM RecognitionObservations r WHERE r.AccessLogId=obs.Id AND r.AccessEligible=FALSE)
        AND obs.IsMatch = TRUE
        AND obs.PersonId = @facePerson
        AND LOWER(obs.CameraId) = LOWER(@faceCamera)
        AND obs.RelatedEventId IS NULL
        AND obs.IsSimulated = acc.IsSimulated
        AND LOWER(credentialPerson.Status) = 'active'
        AND LOWER(obs.Direction) = LOWER(acc.Direction)
        AND cam.Enabled = TRUE
        AND LOWER(cam.AssociatedAccessPointId) = LOWER(AccessCorrelations.AccessPointId)
        AND cam.OperationalPurpose IN ('AccessVerification', 'FaceAccess')
  );";
            correlation.Parameters.AddWithValue("state", state);
            correlation.Parameters.AddWithValue("completed", completedUtc);
            correlation.Parameters.AddWithValue("observation", observationId);
            correlation.Parameters.AddWithValue("facePerson", facePersonId);
            correlation.Parameters.AddWithValue("faceCamera", faceCameraId ?? "");
            correlation.Parameters.AddWithValue("reason", reason ?? "");
            correlation.Parameters.AddWithValue("matched", identitiesMatch);
            correlation.Parameters.AddWithValue("id", accessLogId);
            correlation.Parameters.AddWithValue("version", expectedVersion);

            if (correlation.ExecuteNonQuery() != 1)
            {
                tx.Rollback();
                return false;
            }

            using var access = conn.CreateCommand();
            access.Transaction = tx;
            access.CommandText = @"
UPDATE AccessLogs
SET RelatedEventId = @observation,
    Decision = @decision,
    VerificationLevel = @verification
WHERE Id = @id AND EventClassification = 'Access';";
            access.Parameters.AddWithValue("observation", observationId);
            access.Parameters.AddWithValue("decision", decision);
            access.Parameters.AddWithValue("verification", verification);
            access.Parameters.AddWithValue("id", accessLogId);
            if (access.ExecuteNonQuery() != 1)
            {
                tx.Rollback();
                return false;
            }

            using var observation = conn.CreateCommand();
            observation.Transaction = tx;
            observation.CommandText = @"
UPDATE AccessLogs
SET RelatedEventId = @id
WHERE Id = @observation
  AND EventClassification = 'Observation'
  AND RelatedEventId IS NULL;";
            observation.Parameters.AddWithValue("id", accessLogId);
            observation.Parameters.AddWithValue("observation", observationId);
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
        if (!IsAvailable) return 0;
        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var tx = conn.BeginTransaction();
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;

            // Lock/update correlation rows first, then their AccessLogs.
            // Finalization uses the same order, avoiding an expiry/finalize
            // deadlock across multiple worker processes.
            cmd.CommandText = @"
WITH expired AS (
    UPDATE AccessCorrelations
    SET State = 'Expired',
        CompletedUtc = @now,
        Reason = 'Face verification timed out.',
        Version = Version + 1,
        DoorCommandState = 'Skipped',
        DoorCommandError = 'Face verification timed out.'
    WHERE State = 'AwaitingFace'
      AND ExpiresUtc IS NOT NULL
      AND ExpiresUtc <= @now
    RETURNING AccessLogId
), updated_access AS (
    UPDATE AccessLogs a
    SET Decision = 'Reject', VerificationLevel = 'Unverified'
    WHERE a.Id IN (SELECT AccessLogId FROM expired)
    RETURNING a.Id
)
SELECT COUNT(*) FROM expired;";
            cmd.Parameters.AddWithValue("now", nowUtc);
            int count = Convert.ToInt32(cmd.ExecuteScalar());
            tx.Commit();
            return count;
        }
    }

    public bool TryClaimDoorCommand(
        int accessLogId, int expectedVersion, string controllerId,
        string commandToken, DateTime claimedUtc)
    {
        if (!IsAvailable) return false;
        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
UPDATE AccessCorrelations c
SET DoorControllerId = @controller,
    DoorCommandState = 'Claimed',
    DoorCommandToken = @token,
    DoorCommandClaimedUtc = @claimed
WHERE c.AccessLogId = @id
  AND c.Version = @version
  AND c.State IN ('NotRequired', 'Granted')
  AND c.DoorCommandState = 'NotRequested'
  AND EXISTS (
      SELECT 1 FROM AccessLogs a
      WHERE a.Id = c.AccessLogId
        AND a.EventClassification = 'Access'
        AND a.Decision = 'Grant'
        AND a.VerificationLevel IN ('Verified', 'Correlated')
        AND a.IsSimulated = FALSE
        AND (
            (a.PersonId IS NOT NULL AND EXISTS (
                SELECT 1 FROM Persons p
                WHERE p.Id = a.PersonId
                  AND LOWER(p.Status) = 'active'
            ))
            OR
            (a.PersonId IS NULL AND c.VisitorId IS NOT NULL AND EXISTS (
                SELECT 1 FROM Visitors v
                WHERE v.Id = c.VisitorId
                  AND LOWER(v.Gate) = LOWER(a.CameraId)
                  AND (
                    (LOWER(a.Direction) = 'entry' AND LOWER(v.Status) = 'checked in'
                     AND LOWER(v.PassStatus) = 'active'
                     AND v.ValidUntilUtc IS NOT NULL AND v.ValidUntilUtc >= @claimed)
                    OR
                    (LOWER(a.Direction) = 'exit' AND LOWER(v.Status) = 'checked out')
                  )
            ))
        )
  );";
            cmd.Parameters.AddWithValue("controller", controllerId);
            cmd.Parameters.AddWithValue("token", commandToken);
            cmd.Parameters.AddWithValue("claimed", claimedUtc);
            cmd.Parameters.AddWithValue("id", accessLogId);
            cmd.Parameters.AddWithValue("version", expectedVersion);
            return cmd.ExecuteNonQuery() == 1;
        }
    }

    public bool CompleteDoorCommand(
        int accessLogId, string commandToken, bool succeeded,
        string? error, DateTime completedUtc)
    {
        if (!IsAvailable) return false;
        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
UPDATE AccessCorrelations
SET DoorCommandState = @state,
    DoorCommandCompletedUtc = @completed,
    DoorCommandError = @error
WHERE AccessLogId = @id
  AND DoorCommandState = 'Claimed'
  AND DoorCommandToken = @token;";
            cmd.Parameters.AddWithValue("state", succeeded ? "Succeeded" : "Failed");
            cmd.Parameters.AddWithValue("completed", completedUtc);
            cmd.Parameters.AddWithValue("error", error ?? "");
            cmd.Parameters.AddWithValue("id", accessLogId);
            cmd.Parameters.AddWithValue("token", commandToken);
            return cmd.ExecuteNonQuery() == 1;
        }
    }

    public bool MarkDoorCommandSkipped(
        int accessLogId, int expectedVersion, string reason, DateTime completedUtc)
    {
        if (!IsAvailable) return false;
        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
UPDATE AccessCorrelations
SET DoorCommandState = 'Skipped',
    DoorCommandCompletedUtc = @completed,
    DoorCommandError = @reason
WHERE AccessLogId = @id
  AND Version = @version
  AND DoorCommandState = 'NotRequested';";
            cmd.Parameters.AddWithValue("completed", completedUtc);
            cmd.Parameters.AddWithValue("reason", reason ?? "");
            cmd.Parameters.AddWithValue("id", accessLogId);
            cmd.Parameters.AddWithValue("version", expectedVersion);
            return cmd.ExecuteNonQuery() == 1;
        }
    }

    private static void AddAccessLogParameters(NpgsqlCommand cmd, AccessLog log)
    {
        cmd.Parameters.AddWithValue("ts", log.TimestampUtc);
        cmd.Parameters.AddWithValue("pid", (object?)log.PersonId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("uid", (object?)log.UnknownPersonId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("cam", log.CameraId);
        cmd.Parameters.AddWithValue("simil", log.Similarity);
        cmd.Parameters.AddWithValue("match", log.IsMatch);
        cmd.Parameters.AddWithValue("dir", log.Direction);
        cmd.Parameters.AddWithValue("live", log.LivenessVerified);
        cmd.Parameters.AddWithValue("score", (object?)log.LivenessScore ?? DBNull.Value);
        cmd.Parameters.AddWithValue("dec", log.Decision);
        cmd.Parameters.AddWithValue("cat", log.Category);
        cmd.Parameters.AddWithValue("clip", (object?)log.ClipFile ?? DBNull.Value);
        cmd.Parameters.AddWithValue("cls", log.EventClassification);
        cmd.Parameters.AddWithValue("ver", log.VerificationLevel);
        cmd.Parameters.AddWithValue("rel", (object?)log.RelatedEventId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("sim", log.IsSimulated);
        cmd.Parameters.AddWithValue("snap", (object?)log.SnapshotFile ?? DBNull.Value);
    }

    private static void AddCorrelationParameters(
        NpgsqlCommand cmd, int accessId, AccessCorrelation c)
    {
        cmd.Parameters.AddWithValue("access", accessId);
        cmd.Parameters.AddWithValue("key", c.ReplayKey);
        cmd.Parameters.AddWithValue("credential", c.CredentialReference ?? "");
        cmd.Parameters.AddWithValue("person", NpgsqlDbType.Integer, (object?)c.CredentialPersonId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("visitor", NpgsqlDbType.Integer, (object?)c.VisitorId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("point", c.AccessPointId);
        cmd.Parameters.AddWithValue("required", c.FaceVerificationRequired);
        cmd.Parameters.AddWithValue("state", c.State);
        cmd.Parameters.AddWithValue("started", c.StartedUtc);
        cmd.Parameters.AddWithValue("expires", NpgsqlDbType.TimestampTz, (object?)c.ExpiresUtc ?? DBNull.Value);
        cmd.Parameters.AddWithValue("completed", NpgsqlDbType.TimestampTz, (object?)c.CompletedUtc ?? DBNull.Value);
        cmd.Parameters.AddWithValue("observation", NpgsqlDbType.Integer, (object?)c.FaceObservationId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("facePerson", NpgsqlDbType.Integer, (object?)c.FacePersonId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("faceCamera", c.FaceCameraId ?? "");
        cmd.Parameters.AddWithValue("reason", c.Reason ?? "");
        cmd.Parameters.AddWithValue("version", c.Version);
        cmd.Parameters.AddWithValue("controller", c.DoorControllerId ?? "");
        cmd.Parameters.AddWithValue("doorState", c.DoorCommandState ?? "NotRequested");
        cmd.Parameters.AddWithValue("doorToken", c.DoorCommandToken ?? "");
        cmd.Parameters.AddWithValue("claimed", NpgsqlDbType.TimestampTz, (object?)c.DoorCommandClaimedUtc ?? DBNull.Value);
        cmd.Parameters.AddWithValue("doorCompleted", NpgsqlDbType.TimestampTz, (object?)c.DoorCommandCompletedUtc ?? DBNull.Value);
        cmd.Parameters.AddWithValue("doorError", c.DoorCommandError ?? "");
    }

    private static AccessCorrelation ReadCorrelation(NpgsqlDataReader r) => new()
    {
        AccessLogId = r.GetInt32(0),
        ReplayKey = r.GetString(1),
        CredentialReference = r.GetString(2),
        CredentialPersonId = r.IsDBNull(3) ? null : r.GetInt32(3),
        VisitorId = r.IsDBNull(4) ? null : r.GetInt32(4),
        AccessPointId = r.GetString(5),
        FaceVerificationRequired = r.GetBoolean(6),
        State = r.GetString(7),
        StartedUtc = r.GetDateTime(8),
        ExpiresUtc = r.IsDBNull(9) ? null : r.GetDateTime(9),
        CompletedUtc = r.IsDBNull(10) ? null : r.GetDateTime(10),
        FaceObservationId = r.IsDBNull(11) ? null : r.GetInt32(11),
        FacePersonId = r.IsDBNull(12) ? null : r.GetInt32(12),
        FaceCameraId = r.GetString(13),
        Reason = r.GetString(14),
        Version = r.GetInt32(15),
        DoorControllerId = r.GetString(16),
        DoorCommandState = r.GetString(17),
        DoorCommandToken = r.GetString(18),
        DoorCommandClaimedUtc = r.IsDBNull(19) ? null : r.GetDateTime(19),
        DoorCommandCompletedUtc = r.IsDBNull(20) ? null : r.GetDateTime(20),
        DoorCommandError = r.GetString(21)
    };

    // --- Device Health API ---

    public IEnumerable<DeviceHealth> GetDeviceHealths()
    {
        var list = new List<DeviceHealth>();
        if (!IsAvailable) return list;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT Id, DeviceId, DeviceType, IsOnline, Fps, Resolution, ReconnectCount, EmptyReads, Details, LastSeenUtc, LastFrameUtc FROM DeviceHealth;";

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new DeviceHealth
                {
                    Id = reader.GetInt32(0),
                    DeviceId = reader.GetString(1),
                    DeviceType = reader.GetString(2),
                    IsOnline = reader.GetBoolean(3),
                    Fps = reader.IsDBNull(4) ? null : reader.GetDouble(4),
                    Resolution = reader.IsDBNull(5) ? null : reader.GetString(5),
                    ReconnectCount = reader.IsDBNull(6) ? null : reader.GetInt32(6),
                    EmptyReads = reader.IsDBNull(7) ? null : reader.GetInt32(7),
                    Details = reader.IsDBNull(8) ? null : reader.GetString(8),
                    LastSeenUtc = reader.GetDateTime(9),
                    LastFrameUtc = reader.IsDBNull(10) ? null : reader.GetDateTime(10)
                });
            }
        }
        return list;
    }

    public void SaveDeviceHealth(DeviceHealth health)
    {
        if (!IsAvailable) return;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
INSERT INTO DeviceHealth (DeviceId, DeviceType, IsOnline, Fps, Resolution, ReconnectCount, EmptyReads, Details, LastSeenUtc, LastFrameUtc)
VALUES (@devId, @type, @online, @fps, @res, @reconnects, @emptyReads, @details, @seen, @lastFrame)
ON CONFLICT(DeviceId) DO UPDATE SET
    DeviceType = EXCLUDED.DeviceType,
    IsOnline = EXCLUDED.IsOnline,
    Fps = EXCLUDED.Fps,
    Resolution = EXCLUDED.Resolution,
    ReconnectCount = EXCLUDED.ReconnectCount,
    EmptyReads = EXCLUDED.EmptyReads,
    Details = EXCLUDED.Details,
    LastSeenUtc = EXCLUDED.LastSeenUtc,
    LastFrameUtc = COALESCE(EXCLUDED.LastFrameUtc, DeviceHealth.LastFrameUtc);";
            
            cmd.Parameters.AddWithValue("devId", health.DeviceId);
            cmd.Parameters.AddWithValue("type", health.DeviceType);
            cmd.Parameters.AddWithValue("online", health.IsOnline);
            cmd.Parameters.AddWithValue("fps", (object?)health.Fps ?? DBNull.Value);
            cmd.Parameters.AddWithValue("res", (object?)health.Resolution ?? DBNull.Value);
            cmd.Parameters.AddWithValue("reconnects", (object?)health.ReconnectCount ?? DBNull.Value);
            cmd.Parameters.AddWithValue("emptyReads", (object?)health.EmptyReads ?? DBNull.Value);
            cmd.Parameters.AddWithValue("details", (object?)health.Details ?? DBNull.Value);
            cmd.Parameters.AddWithValue("seen", health.LastSeenUtc);
            // OPS-2c: null keeps the stored last frame time (COALESCE above).
            cmd.Parameters.AddWithValue("lastFrame", health.LastFrameUtc is DateTime lastFrame
                ? (lastFrame.Kind == DateTimeKind.Local ? lastFrame.ToUniversalTime() : DateTime.SpecifyKind(lastFrame, DateTimeKind.Utc))
                : DBNull.Value);

            cmd.ExecuteNonQuery();
        }
    }

    // --- Watchlists API ---

    public IEnumerable<Watchlist> GetWatchlists()
    {
        var list = new List<Watchlist>();
        if (!IsAvailable) return list;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT Id, Name, AlertLevel, CreatedUtc FROM Watchlists;";

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new Watchlist
                {
                    Id = reader.GetInt32(0),
                    Name = reader.GetString(1),
                    AlertLevel = reader.GetString(2),
                    CreatedUtc = reader.GetDateTime(3)
                });
            }
        }
        return list;
    }

    public IEnumerable<WatchlistEntry> GetWatchlistEntries(int watchlistId)
    {
        var list = new List<WatchlistEntry>();
        if (!IsAvailable) return list;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT Id, WatchlistId, PersonId, Notes FROM WatchlistEntries WHERE WatchlistId = @wid;";
            cmd.Parameters.AddWithValue("wid", watchlistId);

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

    // REC-1 R1b: same rows and the same function as SQLite and the mock.
    public string GetPersonRosterStamp()
    {
        if (!IsAvailable) return string.Empty;

        var persons = new List<(int Id, string Name, string Status)>();
        var entries = new List<(string Watchlist, int PersonId)>();

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();

            using (var cmd = conn.CreateCommand())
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

            using (var cmd = conn.CreateCommand())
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

    public void DeleteFaceEmbedding(int id)
    {
        if (!IsAvailable) return;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM FaceEmbeddings WHERE Id = @id;";
            cmd.Parameters.AddWithValue("id", id);
            cmd.ExecuteNonQuery();
        }
    }

    public int SaveWatchlistEntry(WatchlistEntry entry)
    {
        if (!IsAvailable) return -1;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText =
                "INSERT INTO WatchlistEntries (WatchlistId, PersonId, Notes) " +
                "VALUES (@wid, @pid, @notes) RETURNING Id;";
            cmd.Parameters.AddWithValue("wid", entry.WatchlistId);
            cmd.Parameters.AddWithValue("pid", entry.PersonId);
            cmd.Parameters.AddWithValue("notes", (object?)entry.Notes ?? DBNull.Value);
            return Convert.ToInt32(cmd.ExecuteScalar());
        }
    }

    public void DeleteWatchlistEntriesForPerson(int personId)
    {
        if (!IsAvailable) return;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM WatchlistEntries WHERE PersonId = @pid;";
            cmd.Parameters.AddWithValue("pid", personId);
            cmd.ExecuteNonQuery();
        }
    }

    public ObservationAlertAdmission SaveObservationAlert(Alert alert, string category, TimeProvider clock, string? cameraRuntimeKey = null)
    {
        if (!IsAvailable) throw new InvalidOperationException("Observation alert storage is unavailable.");
        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var tx = conn.BeginTransaction();
            var result = ObservationAlertStore.Save(conn, tx, alert, category, clock, cameraRuntimeKey, postgres: true);
            tx.Commit();
            return result;
        }
    }

    public ObservationAlertGroup? GetObservationAlertGroup(int alertId)
    {
        if (!IsAvailable) throw new InvalidOperationException("Observation alert storage is unavailable.");
        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            return ObservationAlertStore.GetGroup(conn, alertId);
        }
    }

    public IReadOnlyList<AlertObservation> GetAlertObservations(int alertId, int offset = 0, int limit = 50)
    {
        if (!IsAvailable) throw new InvalidOperationException("Observation alert storage is unavailable.");
        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            return ObservationAlertStore.GetObservations(conn, alertId, offset, limit);
        }
    }

    public int SaveAlert(Alert alert)
    {
        if (!IsAvailable) return -1;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
INSERT INTO Alerts (TimestampUtc, AlertSource, Message, AlertLevel, IsAcknowledged, AccessLogId, PlateEventId)
VALUES (@ts, @src, @msg, @level, @ack, @logId, @plateEventId)
RETURNING Id;";
            cmd.Parameters.AddWithValue("ts", alert.TimestampUtc);
            cmd.Parameters.AddWithValue("src", alert.AlertSource);
            cmd.Parameters.AddWithValue("msg", alert.Message);
            cmd.Parameters.AddWithValue("level", alert.AlertLevel);
            cmd.Parameters.AddWithValue("ack", alert.IsAcknowledged);
            cmd.Parameters.AddWithValue("logId", (object?)alert.AccessLogId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("plateEventId", (object?)alert.PlateEventId ?? DBNull.Value);

            return Convert.ToInt32(cmd.ExecuteScalar());
        }
    }

    public IEnumerable<Alert> GetRecentAlerts(int limit)
    {
        var list = new List<Alert>();
        if (!IsAvailable) return list;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT Id, TimestampUtc, AlertSource, Message, AlertLevel, IsAcknowledged, AccessLogId, PlateEventId FROM Alerts ORDER BY Id DESC LIMIT @limit;";
            cmd.Parameters.AddWithValue("limit", limit);

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new Alert
                {
                    Id = reader.GetInt32(0),
                    TimestampUtc = reader.GetDateTime(1),
                    AlertSource = reader.GetString(2),
                    Message = reader.GetString(3),
                    AlertLevel = reader.GetString(4),
                    IsAcknowledged = reader.GetBoolean(5),
                    AccessLogId = reader.IsDBNull(6) ? null : reader.GetInt32(6), PlateEventId = reader.IsDBNull(7) ? null : reader.GetInt32(7)
                });
            }
        }
        return list;
    }

    public bool AcknowledgeAlert(int alertId)
    {
        if (!IsAvailable) return false;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE Alerts SET IsAcknowledged = TRUE WHERE Id = @id;";
            cmd.Parameters.AddWithValue("id", alertId);
            return cmd.ExecuteNonQuery() > 0;
        }
    }

    public Alert? GetAlertById(int alertId)
    {
        if (!IsAvailable || alertId <= 0) return null;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT Id, TimestampUtc, AlertSource, Message, AlertLevel, IsAcknowledged, AccessLogId, PlateEventId FROM Alerts WHERE Id = @id;";
            cmd.Parameters.AddWithValue("id", alertId);
            using var reader = cmd.ExecuteReader();
            return reader.Read() ? ReadAlert(reader) : null;
        }
    }

    private static Alert ReadAlert(NpgsqlDataReader reader) => new()
    {
        Id = reader.GetInt32(0),
        TimestampUtc = reader.GetDateTime(1),
        AlertSource = reader.GetString(2),
        Message = reader.GetString(3),
        AlertLevel = reader.GetString(4),
        IsAcknowledged = reader.GetBoolean(5),
        AccessLogId = reader.IsDBNull(6) ? null : reader.GetInt32(6), PlateEventId = reader.IsDBNull(7) ? null : reader.GetInt32(7)
    };

    // --- Incident Management (P4a) ---

    public IEnumerable<Incident> GetIncidents(int limit)
    {
        var list = new List<Incident>();
        if (!IsAvailable) return list;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
SELECT Id, IncidentNumber, Title, Description, Category, Severity, Status,
       AssignedTo, CreatedBy, CreatedUtc, UpdatedUtc, ResolvedUtc, ResolutionSummary
FROM Incidents ORDER BY UpdatedUtc DESC, Id DESC LIMIT @limit;";
            cmd.Parameters.AddWithValue("limit", Math.Clamp(limit, 1, 1000));
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) list.Add(ReadIncident(reader));
        }
        return list;
    }

    public Incident? GetIncidentById(int id)
    {
        if (!IsAvailable || id <= 0) return null;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
SELECT Id, IncidentNumber, Title, Description, Category, Severity, Status,
       AssignedTo, CreatedBy, CreatedUtc, UpdatedUtc, ResolvedUtc, ResolutionSummary
FROM Incidents WHERE Id = @id;";
            cmd.Parameters.AddWithValue("id", id);
            using var reader = cmd.ExecuteReader();
            return reader.Read() ? ReadIncident(reader) : null;
        }
    }

    public Incident? GetIncidentByLink(string linkType, int referenceId, string referenceKey)
    {
        if (!IsAvailable || string.IsNullOrWhiteSpace(linkType)) return null;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
SELECT i.Id, i.IncidentNumber, i.Title, i.Description, i.Category, i.Severity, i.Status,
       i.AssignedTo, i.CreatedBy, i.CreatedUtc, i.UpdatedUtc, i.ResolvedUtc, i.ResolutionSummary
FROM Incidents i
INNER JOIN IncidentLinks l ON l.IncidentId = i.Id
WHERE l.LinkType = @type AND l.ReferenceId = @refId AND l.ReferenceKey = @refKey
ORDER BY i.Id DESC LIMIT 1;";
            cmd.Parameters.AddWithValue("type", linkType.Trim());
            cmd.Parameters.AddWithValue("refId", Math.Max(0, referenceId));
            cmd.Parameters.AddWithValue("refKey", (referenceKey ?? "").Trim());
            using var reader = cmd.ExecuteReader();
            return reader.Read() ? ReadIncident(reader) : null;
        }
    }

    public int SaveIncident(Incident incident)
    {
        if (!IsAvailable) return -1;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            if (incident.Id <= 0)
            {
                cmd.CommandText = @"
INSERT INTO Incidents
(IncidentNumber, Title, Description, Category, Severity, Status, AssignedTo, CreatedBy,
 CreatedUtc, UpdatedUtc, ResolvedUtc, ResolutionSummary)
VALUES
(@number, @title, @description, @category, @severity, @status, @assigned, @createdBy,
 @created, @updated, @resolved, @resolution)
RETURNING Id;";
            }
            else
            {
                cmd.CommandText = @"
UPDATE Incidents SET
    IncidentNumber = @number, Title = @title, Description = @description,
    Category = @category, Severity = @severity, Status = @status,
    AssignedTo = @assigned, CreatedBy = @createdBy, UpdatedUtc = @updated,
    ResolvedUtc = @resolved, ResolutionSummary = @resolution
WHERE Id = @id
RETURNING Id;";
                cmd.Parameters.AddWithValue("id", incident.Id);
            }

            cmd.Parameters.AddWithValue("number", incident.IncidentNumber);
            cmd.Parameters.AddWithValue("title", incident.Title);
            cmd.Parameters.AddWithValue("description", incident.Description ?? "");
            cmd.Parameters.AddWithValue("category", incident.Category);
            cmd.Parameters.AddWithValue("severity", incident.Severity);
            cmd.Parameters.AddWithValue("status", incident.Status);
            cmd.Parameters.AddWithValue("assigned", incident.AssignedTo ?? "");
            cmd.Parameters.AddWithValue("createdBy", incident.CreatedBy ?? "");
            cmd.Parameters.AddWithValue("created", incident.CreatedUtc);
            cmd.Parameters.AddWithValue("updated", incident.UpdatedUtc);
            cmd.Parameters.AddWithValue("resolved", (object?)incident.ResolvedUtc ?? DBNull.Value);
            cmd.Parameters.AddWithValue("resolution", incident.ResolutionSummary ?? "");

            object? result = cmd.ExecuteScalar();
            return result == null ? -1 : Convert.ToInt32(result);
        }
    }

    public bool DeleteIncident(int id)
    {
        if (!IsAvailable || id <= 0) return false;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM Incidents WHERE Id = @id;";
            cmd.Parameters.AddWithValue("id", id);
            return cmd.ExecuteNonQuery() > 0;
        }
    }

    public IEnumerable<IncidentLink> GetIncidentLinks(int incidentId)
    {
        var list = new List<IncidentLink>();
        if (!IsAvailable || incidentId <= 0) return list;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
SELECT Id, IncidentId, LinkType, ReferenceId, ReferenceKey, DisplayLabel, CreatedUtc
FROM IncidentLinks WHERE IncidentId = @id ORDER BY Id;";
            cmd.Parameters.AddWithValue("id", incidentId);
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
                    CreatedUtc = reader.GetDateTime(6)
                });
            }
        }
        return list;
    }

    public int SaveIncidentLink(IncidentLink link)
    {
        if (!IsAvailable) return -1;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var transaction = conn.BeginTransaction();
            if (link.LinkType == "Alert") IncidentGroupEvidenceStore.LockGroup(conn, transaction, link.ReferenceId, true);
            using var cmd = conn.CreateCommand();
            cmd.Transaction = transaction;
            cmd.CommandText = @"
INSERT INTO IncidentLinks
(IncidentId, LinkType, ReferenceId, ReferenceKey, DisplayLabel, CreatedUtc)
VALUES (@incident, @type, @refId, @refKey, @label, @created)
ON CONFLICT DO NOTHING
RETURNING Id;";
            cmd.Parameters.AddWithValue("incident", link.IncidentId);
            cmd.Parameters.AddWithValue("type", link.LinkType);
            cmd.Parameters.AddWithValue("refId", Math.Max(0, link.ReferenceId));
            cmd.Parameters.AddWithValue("refKey", link.ReferenceKey ?? "");
            cmd.Parameters.AddWithValue("label", link.DisplayLabel ?? "");
            cmd.Parameters.AddWithValue("created", link.CreatedUtc);
            object? result = cmd.ExecuteScalar();
            if (link.LinkType == "Alert") IncidentGroupEvidenceStore.Synchronize(conn, transaction, link.ReferenceId, true);
            transaction.Commit();
            return result == null ? -1 : Convert.ToInt32(result);
        }
    }

    public bool ReplaceIncidentLink(int incidentId, string linkType, IncidentLink? replacement)
    {
        if (!IsAvailable || incidentId <= 0 || string.IsNullOrWhiteSpace(linkType)) return false;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var transaction = conn.BeginTransaction();
            try
            {
                using (var delete = conn.CreateCommand())
                {
                    delete.Transaction = transaction;
                    delete.CommandText = "DELETE FROM IncidentLinks WHERE IncidentId = @incident AND LinkType = @type;";
                    delete.Parameters.AddWithValue("incident", incidentId);
                    delete.Parameters.AddWithValue("type", linkType);
                    delete.ExecuteNonQuery();
                }

                if (replacement != null)
                {
                    using var insert = conn.CreateCommand();
                    insert.Transaction = transaction;
                    insert.CommandText = @"
INSERT INTO IncidentLinks
(IncidentId, LinkType, ReferenceId, ReferenceKey, DisplayLabel, CreatedUtc)
VALUES (@incident, @type, @refId, @refKey, @label, @created);";
                    insert.Parameters.AddWithValue("incident", incidentId);
                    insert.Parameters.AddWithValue("type", linkType);
                    insert.Parameters.AddWithValue("refId", Math.Max(0, replacement.ReferenceId));
                    insert.Parameters.AddWithValue("refKey", replacement.ReferenceKey ?? "");
                    insert.Parameters.AddWithValue("label", replacement.DisplayLabel ?? "");
                    insert.Parameters.AddWithValue("created", replacement.CreatedUtc);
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
        if (!IsAvailable || incidentId <= 0) return list;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
SELECT Id, IncidentId, NoteType, Text, CreatedBy, CreatedUtc
FROM IncidentNotes WHERE IncidentId = @id ORDER BY Id DESC;";
            cmd.Parameters.AddWithValue("id", incidentId);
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
                    CreatedUtc = reader.GetDateTime(5)
                });
            }
        }
        return list;
    }

    public int SaveIncidentNote(IncidentNote note)
    {
        if (!IsAvailable) return -1;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
INSERT INTO IncidentNotes (IncidentId, NoteType, Text, CreatedBy, CreatedUtc)
VALUES (@incident, @type, @text, @createdBy, @created)
RETURNING Id;";
            cmd.Parameters.AddWithValue("incident", note.IncidentId);
            cmd.Parameters.AddWithValue("type", note.NoteType ?? "Comment");
            cmd.Parameters.AddWithValue("text", note.Text);
            cmd.Parameters.AddWithValue("createdBy", note.CreatedBy ?? "");
            cmd.Parameters.AddWithValue("created", note.CreatedUtc);
            return Convert.ToInt32(cmd.ExecuteScalar());
        }
    }

    public IEnumerable<IncidentEvidence> GetIncidentEvidence(int incidentId) => ReadIncidentEvidenceList("WHERE IncidentId=@incident ORDER BY Id DESC", incidentId);

    public IncidentEvidence? GetIncidentEvidenceById(int id)
    {
        if (!IsAvailable || id <= 0) return null;
        lock (_sync)
        {
            using var conn=new NpgsqlConnection(_connectionString); conn.Open(); using var cmd=conn.CreateCommand();
            cmd.CommandText=@"SELECT Id, IncidentId, EvidenceType, StorageArea, FileName, SourceType, SourceId, DisplayName, Status, Sha256, FileSizeBytes, HoldReason, HeldBy, HeldUtc, ReleasedBy, ReleasedUtc, ReleaseReason, CreatedUtc, UpdatedUtc FROM IncidentEvidence WHERE Id=@id;"; cmd.Parameters.AddWithValue("id",id); using var r=cmd.ExecuteReader(); return r.Read()?ReadIncidentEvidence(r):null;
        }
    }

    public IEnumerable<IncidentEvidence> GetActiveIncidentEvidenceHolds() => ReadIncidentEvidenceList("WHERE Status IN ('Pending','Held')", null);

    private IEnumerable<IncidentEvidence> ReadIncidentEvidenceList(string where, int? incidentId)
    {
        var list=new List<IncidentEvidence>(); if(!IsAvailable) return list; lock(_sync)
        {
            using var conn=new NpgsqlConnection(_connectionString); conn.Open(); using var cmd=conn.CreateCommand();
            cmd.CommandText=$"SELECT Id, IncidentId, EvidenceType, StorageArea, FileName, SourceType, SourceId, DisplayName, Status, Sha256, FileSizeBytes, HoldReason, HeldBy, HeldUtc, ReleasedBy, ReleasedUtc, ReleaseReason, CreatedUtc, UpdatedUtc FROM IncidentEvidence {where};"; if(incidentId.HasValue) cmd.Parameters.AddWithValue("incident",incidentId.Value); using var r=cmd.ExecuteReader(); while(r.Read()) list.Add(ReadIncidentEvidence(r));
        } return list;
    }

    public int SaveIncidentEvidence(IncidentEvidence e)
    {
        if(!IsAvailable) return -1; lock(_sync)
        {
            using var conn=new NpgsqlConnection(_connectionString); conn.Open(); using var cmd=conn.CreateCommand();
            if(e.Id<=0) cmd.CommandText=@"INSERT INTO IncidentEvidence (IncidentId,EvidenceType,StorageArea,FileName,SourceType,SourceId,DisplayName,Status,Sha256,FileSizeBytes,HoldReason,HeldBy,HeldUtc,ReleasedBy,ReleasedUtc,ReleaseReason,CreatedUtc,UpdatedUtc) VALUES (@incident,@type,@area,@file,@sourceType,@sourceId,@display,@status,@sha,@size,@reason,@heldBy,@heldUtc,@releasedBy,@releasedUtc,@releaseReason,@created,@updated) ON CONFLICT (IncidentId,StorageArea,FileName) DO UPDATE SET EvidenceType=EXCLUDED.EvidenceType,SourceType=EXCLUDED.SourceType,SourceId=EXCLUDED.SourceId,DisplayName=EXCLUDED.DisplayName,Status=EXCLUDED.Status,Sha256=EXCLUDED.Sha256,FileSizeBytes=EXCLUDED.FileSizeBytes,HoldReason=EXCLUDED.HoldReason,HeldBy=EXCLUDED.HeldBy,HeldUtc=EXCLUDED.HeldUtc,ReleasedBy=EXCLUDED.ReleasedBy,ReleasedUtc=EXCLUDED.ReleasedUtc,ReleaseReason=EXCLUDED.ReleaseReason,UpdatedUtc=EXCLUDED.UpdatedUtc RETURNING Id;";
            else { cmd.CommandText=@"UPDATE IncidentEvidence SET EvidenceType=@type,StorageArea=@area,FileName=@file,SourceType=@sourceType,SourceId=@sourceId,DisplayName=@display,Status=@status,Sha256=@sha,FileSizeBytes=@size,HoldReason=@reason,HeldBy=@heldBy,HeldUtc=@heldUtc,ReleasedBy=@releasedBy,ReleasedUtc=@releasedUtc,ReleaseReason=@releaseReason,UpdatedUtc=@updated WHERE Id=@id RETURNING Id;"; cmd.Parameters.AddWithValue("id",e.Id); }
            cmd.Parameters.AddWithValue("incident",e.IncidentId); cmd.Parameters.AddWithValue("type",e.EvidenceType); cmd.Parameters.AddWithValue("area",e.StorageArea); cmd.Parameters.AddWithValue("file",e.FileName); cmd.Parameters.AddWithValue("sourceType",e.SourceType??""); cmd.Parameters.AddWithValue("sourceId",e.SourceId); cmd.Parameters.AddWithValue("display",e.DisplayName??""); cmd.Parameters.AddWithValue("status",e.Status); cmd.Parameters.AddWithValue("sha",e.Sha256??""); cmd.Parameters.AddWithValue("size",e.FileSizeBytes); cmd.Parameters.AddWithValue("reason",e.HoldReason??""); cmd.Parameters.AddWithValue("heldBy",e.HeldBy??""); cmd.Parameters.AddWithValue("heldUtc",e.HeldUtc); cmd.Parameters.AddWithValue("releasedBy",e.ReleasedBy??""); cmd.Parameters.AddWithValue("releasedUtc",(object?)e.ReleasedUtc??DBNull.Value); cmd.Parameters.AddWithValue("releaseReason",e.ReleaseReason??""); cmd.Parameters.AddWithValue("created",e.CreatedUtc); cmd.Parameters.AddWithValue("updated",e.UpdatedUtc); return Convert.ToInt32(cmd.ExecuteScalar());
        }
    }

    private static IncidentEvidence ReadIncidentEvidence(NpgsqlDataReader r) => new()
    {
        Id=r.GetInt32(0), IncidentId=r.GetInt32(1), EvidenceType=r.GetString(2), StorageArea=r.GetString(3), FileName=r.GetString(4), SourceType=r.GetString(5), SourceId=r.GetInt32(6), DisplayName=r.GetString(7), Status=r.GetString(8), Sha256=r.GetString(9), FileSizeBytes=r.GetInt64(10), HoldReason=r.GetString(11), HeldBy=r.GetString(12), HeldUtc=r.GetDateTime(13), ReleasedBy=r.GetString(14), ReleasedUtc=r.IsDBNull(15)?null:r.GetDateTime(15), ReleaseReason=r.GetString(16), CreatedUtc=r.GetDateTime(17), UpdatedUtc=r.GetDateTime(18)
    };

    private static Incident ReadIncident(NpgsqlDataReader reader) => new()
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
        CreatedUtc = reader.GetDateTime(9),
        UpdatedUtc = reader.GetDateTime(10),
        ResolvedUtc = reader.IsDBNull(11) ? null : reader.GetDateTime(11),
        ResolutionSummary = reader.GetString(12)
    };

    // --- Transactional Outbox API ---

    public void SaveOutboxMessage(OutboxMessage message)
    {
        if (!IsAvailable) return;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
INSERT INTO OutboxMessages (Id, Type, Content, CreatedUtc)
VALUES (@id, @type, @content, @created);";
            cmd.Parameters.AddWithValue("id", message.Id);
            cmd.Parameters.AddWithValue("type", message.Type);
            cmd.Parameters.AddWithValue("content", message.Content);
            cmd.Parameters.AddWithValue("created", message.CreatedUtc);
            cmd.ExecuteNonQuery();
        }
    }

    public IEnumerable<OutboxMessage> GetUnprocessedOutboxMessages()
    {
        var list = new List<OutboxMessage>();
        if (!IsAvailable) return list;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT Id, Type, Content, CreatedUtc FROM OutboxMessages WHERE ProcessedUtc IS NULL;";

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new OutboxMessage
                {
                    Id = reader.GetGuid(0),
                    Type = reader.GetString(1),
                    Content = reader.GetString(2),
                    CreatedUtc = reader.GetDateTime(3)
                });
            }
        }
        return list;
    }

    public void MarkOutboxMessageProcessed(Guid id, string? error)
    {
        if (!IsAvailable) return;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE OutboxMessages SET ProcessedUtc = CURRENT_TIMESTAMP, Error = @err WHERE Id = @id;";
            cmd.Parameters.AddWithValue("err", (object?)error ?? DBNull.Value);
            cmd.Parameters.AddWithValue("id", id);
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
        if (!IsAvailable) return list;
        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT Id, Name, Description, Enabled FROM RestrictedAreas ORDER BY Name;";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new RestrictedArea
                {
                    Id = reader.GetInt32(0),
                    Name = reader.GetString(1),
                    Description = reader.GetString(2),
                    Enabled = reader.GetBoolean(3)
                });
            }
        }
        return list;
    }

    public int SaveRestrictedArea(RestrictedArea area)
    {
        if (!IsAvailable) return 0;
        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            if (area.Id > 0)
            {
                cmd.CommandText = "UPDATE RestrictedAreas SET Name = @n, Description = @d, Enabled = @e WHERE Id = @id;";
                cmd.Parameters.AddWithValue("id", area.Id);
            }
            else
            {
                cmd.CommandText = "INSERT INTO RestrictedAreas (Name, Description, Enabled) VALUES (@n, @d, @e) RETURNING Id;";
            }
            cmd.Parameters.AddWithValue("n", area.Name);
            cmd.Parameters.AddWithValue("d", area.Description ?? "");
            cmd.Parameters.AddWithValue("e", area.Enabled);

            if (area.Id > 0) { cmd.ExecuteNonQuery(); return area.Id; }
            return Convert.ToInt32(cmd.ExecuteScalar());
        }
    }

    public void DeleteRestrictedArea(int id)
    {
        if (!IsAvailable) return;
        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM RestrictedAreaMembers WHERE AreaId = @id; DELETE FROM RestrictedAreas WHERE Id = @id; UPDATE Cameras SET RestrictedAreaId = NULL WHERE RestrictedAreaId = @id;";
            cmd.Parameters.AddWithValue("id", id);
            cmd.ExecuteNonQuery();
        }
    }

    public IEnumerable<int> GetRestrictedAreaMembers(int areaId)
    {
        var list = new List<int>();
        if (!IsAvailable) return list;
        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT PersonId FROM RestrictedAreaMembers WHERE AreaId = @id;";
            cmd.Parameters.AddWithValue("id", areaId);
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) list.Add(reader.GetInt32(0));
        }
        return list;
    }

    public void SetRestrictedAreaMembers(int areaId, IEnumerable<int> personIds)
    {
        if (!IsAvailable) return;
        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using (var del = conn.CreateCommand())
            {
                del.CommandText = "DELETE FROM RestrictedAreaMembers WHERE AreaId = @id;";
                del.Parameters.AddWithValue("id", areaId);
                del.ExecuteNonQuery();
            }
            foreach (int pid in personIds.Distinct())
            {
                using var ins = conn.CreateCommand();
                ins.CommandText = "INSERT INTO RestrictedAreaMembers (AreaId, PersonId) VALUES (@a, @p);";
                ins.Parameters.AddWithValue("a", areaId);
                ins.Parameters.AddWithValue("p", pid);
                ins.ExecuteNonQuery();
            }
        }
    }

    public IEnumerable<AccessProfile> GetAccessProfiles()
    {
        var list = new List<AccessProfile>();
        if (!IsAvailable) return list;
        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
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
        if (!IsAvailable) return null;
        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"SELECT Id, Name, Description, Enabled, SubjectType, SubjectId, SubjectKey,
ValidFromUtc, ValidUntilUtc, Priority, CreatedUtc, UpdatedUtc
FROM AccessProfiles WHERE Id=@id LIMIT 1;";
            cmd.Parameters.AddWithValue("id", id);
            using var reader = cmd.ExecuteReader();
            return reader.Read() ? ReadAccessProfile(reader) : null;
        }
    }

    public IEnumerable<AccessProfileTarget> GetAccessProfileTargets(int accessProfileId)
    {
        var list = new List<AccessProfileTarget>();
        if (!IsAvailable) return list;
        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT Id, AccessProfileId, TargetType, TargetKey FROM AccessProfileTargets WHERE AccessProfileId=@id ORDER BY TargetType,TargetKey;";
            cmd.Parameters.AddWithValue("id", accessProfileId);
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) list.Add(new AccessProfileTarget { Id=reader.GetInt32(0), AccessProfileId=reader.GetInt32(1), TargetType=reader.GetString(2), TargetKey=reader.GetString(3) });
        }
        return list;
    }

    public IEnumerable<AccessScheduleWindow> GetAccessScheduleWindows(int accessProfileId)
    {
        var list = new List<AccessScheduleWindow>();
        if (!IsAvailable) return list;
        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT Id,AccessProfileId,DayOfWeek,StartMinute,EndMinute FROM AccessScheduleWindows WHERE AccessProfileId=@id ORDER BY DayOfWeek,StartMinute;";
            cmd.Parameters.AddWithValue("id", accessProfileId);
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) list.Add(new AccessScheduleWindow { Id=reader.GetInt32(0), AccessProfileId=reader.GetInt32(1), DayOfWeek=reader.GetInt32(2), StartMinute=reader.GetInt32(3), EndMinute=reader.GetInt32(4) });
        }
        return list;
    }

    public IEnumerable<AccessBlackoutDate> GetAccessBlackoutDates(int accessProfileId)
    {
        var list = new List<AccessBlackoutDate>();
        if (!IsAvailable) return list;
        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT Id,AccessProfileId,DateUtc,Reason FROM AccessBlackoutDates WHERE AccessProfileId=@id ORDER BY DateUtc;";
            cmd.Parameters.AddWithValue("id", accessProfileId);
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) list.Add(new AccessBlackoutDate { Id=reader.GetInt32(0), AccessProfileId=reader.GetInt32(1), DateUtc=DateTime.SpecifyKind(reader.GetDateTime(2).Date, DateTimeKind.Utc), Reason=reader.GetString(3) });
        }
        return list;
    }

    public int SaveAccessProfileBundle(
        AccessProfile profile,
        IEnumerable<AccessProfileTarget> targets,
        IEnumerable<AccessScheduleWindow> schedules,
        IEnumerable<AccessBlackoutDate> blackouts)
    {
        if (!IsAvailable) return 0;
        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var tx = conn.BeginTransaction();
            int id = profile.Id;
            if (id > 0)
            {
                using var update = conn.CreateCommand();
                update.Transaction = tx;
                update.CommandText = @"UPDATE AccessProfiles SET Name=@n,Description=@d,Enabled=@e,SubjectType=@st,SubjectId=@sid,SubjectKey=@sk,ValidFromUtc=@vf,ValidUntilUtc=@vu,Priority=@p,UpdatedUtc=@uu WHERE Id=@id;";
                AddAccessProfileParameters(update, profile);
                update.Parameters.AddWithValue("id", id);
                if (update.ExecuteNonQuery() != 1) { tx.Rollback(); return 0; }
            }
            else
            {
                using var insert = conn.CreateCommand();
                insert.Transaction = tx;
                insert.CommandText = @"INSERT INTO AccessProfiles(Name,Description,Enabled,SubjectType,SubjectId,SubjectKey,ValidFromUtc,ValidUntilUtc,Priority,CreatedUtc,UpdatedUtc)
VALUES(@n,@d,@e,@st,@sid,@sk,@vf,@vu,@p,@cu,@uu) RETURNING Id;";
                AddAccessProfileParameters(insert, profile);
                id = Convert.ToInt32(insert.ExecuteScalar());
            }

            using (var clear = conn.CreateCommand())
            {
                clear.Transaction = tx;
                clear.CommandText = @"DELETE FROM AccessProfileTargets WHERE AccessProfileId=@id;
DELETE FROM AccessScheduleWindows WHERE AccessProfileId=@id;
DELETE FROM AccessBlackoutDates WHERE AccessProfileId=@id;";
                clear.Parameters.AddWithValue("id", id);
                clear.ExecuteNonQuery();
            }

            foreach (var target in targets.DistinctBy(t => $"{t.TargetType}|{t.TargetKey}", StringComparer.OrdinalIgnoreCase))
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "INSERT INTO AccessProfileTargets(AccessProfileId,TargetType,TargetKey) VALUES(@id,@t,@k);";
                cmd.Parameters.AddWithValue("id", id); cmd.Parameters.AddWithValue("t", target.TargetType); cmd.Parameters.AddWithValue("k", target.TargetKey); cmd.ExecuteNonQuery();
            }
            foreach (var window in schedules.DistinctBy(w => $"{w.DayOfWeek}|{w.StartMinute}|{w.EndMinute}"))
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "INSERT INTO AccessScheduleWindows(AccessProfileId,DayOfWeek,StartMinute,EndMinute) VALUES(@id,@d,@s,@e);";
                cmd.Parameters.AddWithValue("id", id); cmd.Parameters.AddWithValue("d", window.DayOfWeek); cmd.Parameters.AddWithValue("s", window.StartMinute); cmd.Parameters.AddWithValue("e", window.EndMinute); cmd.ExecuteNonQuery();
            }
            foreach (var blackout in blackouts.DistinctBy(b => b.DateUtc.Date))
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "INSERT INTO AccessBlackoutDates(AccessProfileId,DateUtc,Reason) VALUES(@id,@date,@r);";
                cmd.Parameters.AddWithValue("id", id);
                cmd.Parameters.AddWithValue("date", NpgsqlDbType.Date, blackout.DateUtc.Date);
                cmd.Parameters.AddWithValue("r", blackout.Reason ?? "");
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
            return id;
        }
    }

    public bool DeleteAccessProfile(int id)
    {
        if (!IsAvailable) return false;
        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var tx = conn.BeginTransaction();
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"DELETE FROM AccessProfileTargets WHERE AccessProfileId=@id;
DELETE FROM AccessScheduleWindows WHERE AccessProfileId=@id;
DELETE FROM AccessBlackoutDates WHERE AccessProfileId=@id;
DELETE FROM AccessProfiles WHERE Id=@id;";
            cmd.Parameters.AddWithValue("id", id);
            int changed = cmd.ExecuteNonQuery();
            tx.Commit();
            return changed > 0;
        }
    }

    private static AccessProfile ReadAccessProfile(NpgsqlDataReader reader) => new()
    {
        Id=reader.GetInt32(0), Name=reader.GetString(1), Description=reader.GetString(2), Enabled=reader.GetBoolean(3),
        SubjectType=reader.GetString(4), SubjectId=reader.IsDBNull(5)?null:reader.GetInt32(5), SubjectKey=reader.GetString(6),
        ValidFromUtc=reader.IsDBNull(7)?null:reader.GetDateTime(7).ToUniversalTime(),
        ValidUntilUtc=reader.IsDBNull(8)?null:reader.GetDateTime(8).ToUniversalTime(), Priority=reader.GetInt32(9),
        CreatedUtc=reader.GetDateTime(10).ToUniversalTime(), UpdatedUtc=reader.GetDateTime(11).ToUniversalTime()
    };

    private static void AddAccessProfileParameters(NpgsqlCommand cmd, AccessProfile profile)
    {
        cmd.Parameters.AddWithValue("n", profile.Name);
        cmd.Parameters.AddWithValue("d", profile.Description ?? "");
        cmd.Parameters.AddWithValue("e", profile.Enabled);
        cmd.Parameters.AddWithValue("st", profile.SubjectType);
        cmd.Parameters.AddWithValue("sid", NpgsqlDbType.Integer, (object?)profile.SubjectId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("sk", profile.SubjectKey ?? "");
        cmd.Parameters.AddWithValue("vf", NpgsqlDbType.TimestampTz, (object?)profile.ValidFromUtc?.ToUniversalTime() ?? DBNull.Value);
        cmd.Parameters.AddWithValue("vu", NpgsqlDbType.TimestampTz, (object?)profile.ValidUntilUtc?.ToUniversalTime() ?? DBNull.Value);
        cmd.Parameters.AddWithValue("p", profile.Priority);
        cmd.Parameters.AddWithValue("cu", profile.CreatedUtc.ToUniversalTime());
        cmd.Parameters.AddWithValue("uu", profile.UpdatedUtc.ToUniversalTime());
    }

    public IEnumerable<CameraDevice> GetCameras()
    {
        var list = new List<CameraDevice>();
        if (!IsAvailable) return list;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT Id, Name, Source, Enabled, ShowPreview, Direction, Purpose, OperationalPurpose, IsEntryExitSource, AssociatedAccessPointId, RestrictedAreaId, DoorControllerId, SourceCredential FROM Cameras;";

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new CameraDevice
                {
                    Id = reader.GetInt32(0),
                    Name = reader.GetString(1),
                    Source = reader.GetString(2),
                    Enabled = reader.GetBoolean(3),
                    ShowPreview = reader.GetBoolean(4),
                    Direction = reader.GetString(5),
                    Purpose = reader.GetString(6),
                    OperationalPurpose = reader.GetString(7),
                    IsEntryExitSource = reader.GetBoolean(8),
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
        if (!IsAvailable) return 0;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();

            if (camera.Id > 0)
            {
                cmd.CommandText = @"
                    UPDATE Cameras 
                    SET Name = @name, Source = @source, Enabled = @enabled, ShowPreview = @show, Direction = @dir, Purpose = @pur, OperationalPurpose = @opur, IsEntryExitSource = @eesrc, AssociatedAccessPointId = @assoc, RestrictedAreaId = @raid, DoorControllerId = @door, SourceCredential = @cred 
                    WHERE Id = @id;";
                cmd.Parameters.AddWithValue("id", camera.Id);
            }
            else
            {
                cmd.CommandText = @"
                    INSERT INTO Cameras (Name, Source, Enabled, ShowPreview, Direction, Purpose, OperationalPurpose, IsEntryExitSource, AssociatedAccessPointId, RestrictedAreaId, DoorControllerId, SourceCredential) 
                    VALUES (@name, @source, @enabled, @show, @dir, @pur, @opur, @eesrc, @assoc, @raid, @door, @cred)
                    RETURNING Id;";
            }

            cmd.Parameters.AddWithValue("name", camera.Name);
            cmd.Parameters.AddWithValue("source", camera.Source);
            cmd.Parameters.AddWithValue("enabled", camera.Enabled);
            cmd.Parameters.AddWithValue("show", camera.ShowPreview);
            cmd.Parameters.AddWithValue("dir", camera.Direction);
            cmd.Parameters.AddWithValue("pur", camera.Purpose);
            cmd.Parameters.AddWithValue("opur", camera.OperationalPurpose);
            cmd.Parameters.AddWithValue("eesrc", camera.IsEntryExitSource);
            cmd.Parameters.AddWithValue("assoc", camera.AssociatedAccessPointId ?? "");
            cmd.Parameters.AddWithValue("raid", (object?)camera.RestrictedAreaId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("door", camera.DoorControllerId ?? "");
            cmd.Parameters.AddWithValue("cred", camera.SourceCredential ?? "");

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
        if (!IsAvailable) return;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM Cameras WHERE Id = @id;";
            cmd.Parameters.AddWithValue("id", id);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// SEC-1: VACUUM FULL rewrites the Cameras table so replaced plain-text
    /// credentials leave its data files. PostgreSQL WAL segments and any WAL
    /// archive still hold history until they recycle: treat them like backups.
    /// </summary>
    public bool ScrubFreedPages()
    {
        if (!IsAvailable) return false;

        lock (_sync)
        {
            try
            {
                using var conn = new NpgsqlConnection(_connectionString);
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "VACUUM FULL Cameras;";
                cmd.ExecuteNonQuery();
                return true;
            }
            catch (NpgsqlException ex)
            {
                _logger.LogWarning("Cameras VACUUM FULL could not finish: {Error}", ex.Message);
                return false;
            }
        }
    }

    public IEnumerable<User> GetUsers()
    {
        var list = new List<User>();
        if (!IsAvailable) return list;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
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
                    IsActive = reader.GetBoolean(5),
                    MustChangePassword = reader.GetBoolean(6),
                    CreatedUtc = reader.GetDateTime(7),
                    LastLoginUtc = reader.IsDBNull(8) ? null : reader.GetDateTime(8)
                });
            }
        }
        return list;
    }

    public User? GetUserByUsername(string username)
    {
        if (!IsAvailable) return null;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT Id, Username, PasswordHash, DisplayName, Role, IsActive, MustChangePassword, CreatedUtc, LastLoginUtc FROM Users WHERE Username = @username;";
            cmd.Parameters.AddWithValue("username", username);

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
                    IsActive = reader.GetBoolean(5),
                    MustChangePassword = reader.GetBoolean(6),
                    CreatedUtc = reader.GetDateTime(7),
                    LastLoginUtc = reader.IsDBNull(8) ? null : reader.GetDateTime(8)
                };
            }
        }
        return null;
    }

    public int SaveUser(User user)
    {
        if (!IsAvailable) return 0;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();

            if (user.Id > 0)
            {
                cmd.CommandText = @"
                    UPDATE Users 
                    SET Username = @username, PasswordHash = @hash, DisplayName = @display, Role = @role, 
                        IsActive = @active, MustChangePassword = @must, LastLoginUtc = @last 
                    WHERE Id = @id;";
                cmd.Parameters.AddWithValue("id", user.Id);
            }
            else
            {
                cmd.CommandText = @"
                    INSERT INTO Users (Username, PasswordHash, DisplayName, Role, IsActive, MustChangePassword, CreatedUtc, LastLoginUtc) 
                    VALUES (@username, @hash, @display, @role, @active, @must, @created, @last)
                    RETURNING Id;";
            }

            cmd.Parameters.AddWithValue("username", user.Username);
            cmd.Parameters.AddWithValue("hash", user.PasswordHash);
            cmd.Parameters.AddWithValue("display", user.DisplayName);
            cmd.Parameters.AddWithValue("role", user.Role);
            cmd.Parameters.AddWithValue("active", user.IsActive);
            cmd.Parameters.AddWithValue("must", user.MustChangePassword);
            cmd.Parameters.AddWithValue("created", user.CreatedUtc);
            cmd.Parameters.AddWithValue("last", (object?)user.LastLoginUtc ?? DBNull.Value);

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
        if (!IsAvailable) return;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM Users WHERE Id = @id;";
            cmd.Parameters.AddWithValue("id", id);
            cmd.ExecuteNonQuery();
        }
    }

    public IEnumerable<string> GetUserCameras(int userId)
    {
        var names = new List<string>();
        if (!IsAvailable) return names;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT CameraName FROM UserCameras WHERE UserId = @uid;";
            cmd.Parameters.AddWithValue("uid", userId);

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                names.Add(reader.GetString(0));
        }
        return names;
    }

    public void SetUserCameras(int userId, IEnumerable<string> cameraNames)
    {
        if (!IsAvailable) return;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var transaction = conn.BeginTransaction();

            using (var delete = conn.CreateCommand())
            {
                delete.Transaction = transaction;
                delete.CommandText = "DELETE FROM UserCameras WHERE UserId = @uid;";
                delete.Parameters.AddWithValue("uid", userId);
                delete.ExecuteNonQuery();
            }

            foreach (var name in cameraNames.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                using var insert = conn.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText = @"
INSERT INTO UserCameras (UserId, CameraName) VALUES (@uid, @name)
ON CONFLICT (UserId, CameraName) DO NOTHING;";
                insert.Parameters.AddWithValue("uid", userId);
                insert.Parameters.AddWithValue("name", name);
                insert.ExecuteNonQuery();
            }

            transaction.Commit();
        }
    }

    public IEnumerable<int> GetUserPersons(int userId)
    {
        var ids = new List<int>();
        if (!IsAvailable) return ids;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT PersonId FROM UserPersons WHERE UserId = @uid;";
            cmd.Parameters.AddWithValue("uid", userId);

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                ids.Add(reader.GetInt32(0));
        }
        return ids;
    }

    public void SetUserPersons(int userId, IEnumerable<int> personIds)
    {
        if (!IsAvailable) return;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var transaction = conn.BeginTransaction();

            using (var delete = conn.CreateCommand())
            {
                delete.Transaction = transaction;
                delete.CommandText = "DELETE FROM UserPersons WHERE UserId = @uid;";
                delete.Parameters.AddWithValue("uid", userId);
                delete.ExecuteNonQuery();
            }

            foreach (var personId in personIds.Distinct())
            {
                using var insert = conn.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText = @"
INSERT INTO UserPersons (UserId, PersonId) VALUES (@uid, @pid)
ON CONFLICT (UserId, PersonId) DO NOTHING;";
                insert.Parameters.AddWithValue("uid", userId);
                insert.Parameters.AddWithValue("pid", personId);
                insert.ExecuteNonQuery();
            }

            transaction.Commit();
        }
    }

    public void AddUserPerson(int userId, int personId)
    {
        if (!IsAvailable) return;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
INSERT INTO UserPersons (UserId, PersonId) VALUES (@uid, @pid)
ON CONFLICT (UserId, PersonId) DO NOTHING;";
            cmd.Parameters.AddWithValue("uid", userId);
            cmd.Parameters.AddWithValue("pid", personId);
            cmd.ExecuteNonQuery();
        }
    }

    public IReadOnlyList<EvidenceOwner> FindEvidenceOwners(string fileName)
    {
        var owners = new List<EvidenceOwner>();
        if (!IsAvailable || string.IsNullOrWhiteSpace(fileName)) return owners;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
SELECT 'AccessLog'::text, Id, CameraId::text, PersonId FROM AccessLogs WHERE SnapshotFile = @file
UNION ALL SELECT 'AccessLog'::text, Id, CameraId::text, PersonId FROM AccessLogs WHERE ClipFile = @file
UNION ALL SELECT 'UnknownPerson'::text, Id, CameraId::text, NULL::integer FROM UnknownPersons WHERE BestSnapshotFile = @file
UNION ALL SELECT 'PlateEvent'::text, Id, CameraId::text, NULL::integer FROM PlateEvents WHERE CropFile = @file
UNION ALL SELECT 'PlateEvent'::text, Id, CameraId::text, NULL::integer FROM PlateEvents WHERE ClipFile = @file
LIMIT 50;";
            cmd.Parameters.AddWithValue("file", fileName);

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
        if (!IsAvailable || personId <= 0 || cameraNames == null) return false;

        var names = cameraNames
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Select(n => n.ToLowerInvariant())
            .Distinct(StringComparer.Ordinal)
            .Take(500)
            .ToArray();
        if (names.Length == 0) return false;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText =
                "SELECT EXISTS (SELECT 1 FROM AccessLogs WHERE PersonId = @pid AND lower(CameraId) = ANY(@cams));";
            cmd.Parameters.AddWithValue("pid", personId);
            cmd.Parameters.AddWithValue("cams", names);
            return cmd.ExecuteScalar() is true;
        }
    }

    public int MarkEvidenceExpired(string storageArea, IReadOnlyCollection<string> fileNames, DateTime expiredUtc)
    {
        var statements = EvidenceExpiryStatements.For(storageArea);
        if (!IsAvailable || fileNames == null || statements.Length == 0) return 0;
        var names = EvidenceExpiryStatements.Names(fileNames);
        if (names.Count == 0) return 0;
        var stamp = expiredUtc.Kind == DateTimeKind.Utc ? expiredUtc : expiredUtc.ToUniversalTime();

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var tx = conn.BeginTransaction();
            int changed = 0;
            foreach (var chunk in names.Chunk(EvidenceExpiryStatements.ChunkSize))
            {
                foreach (var statement in statements)
                {
                    using var cmd = conn.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = statement.Replace("{files}", EvidenceExpiryStatements.Placeholders(chunk.Length));
                    for (int i = 0; i < chunk.Length; i++)
                        cmd.Parameters.AddWithValue("f" + i, chunk[i]);
                    cmd.Parameters.AddWithValue("expired", stamp);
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
        if (!IsAvailable) return list;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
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
                    Enabled = reader.GetBoolean(3),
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
        if (!IsAvailable) return -1;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            if (rule.Id <= 0)
            {
                cmd.CommandText = @"
INSERT INTO AlertRules (RuleKey, DisplayName, Enabled, Recipients, CooldownMinutes, ThresholdMinutes)
VALUES (@key, @name, @enabled, @rcpt, @cool, @thresh)
RETURNING Id;";
            }
            else
            {
                cmd.CommandText = @"
UPDATE AlertRules SET
    RuleKey = @key, DisplayName = @name, Enabled = @enabled,
    Recipients = @rcpt, CooldownMinutes = @cool, ThresholdMinutes = @thresh
WHERE Id = @id
RETURNING Id;";
                cmd.Parameters.AddWithValue("id", rule.Id);
            }

            cmd.Parameters.AddWithValue("key", rule.RuleKey);
            cmd.Parameters.AddWithValue("name", rule.DisplayName);
            cmd.Parameters.AddWithValue("enabled", rule.Enabled);
            cmd.Parameters.AddWithValue("rcpt", rule.Recipients);
            cmd.Parameters.AddWithValue("cool", rule.CooldownMinutes);
            cmd.Parameters.AddWithValue("thresh", rule.ThresholdMinutes);

            return Convert.ToInt32(cmd.ExecuteScalar());
        }
    }

    public IEnumerable<NotificationRecord> GetRecentNotifications(int limit)
    {
        var list = new List<NotificationRecord>();
        if (!IsAvailable) return list;
        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"SELECT Id, TimestampUtc, RuleKey, Subject, Channel, Status, Error, Recipients, Body, AttemptCount, NextAttemptUtc, IdempotencyKey, LeaseOwner, LeaseExpiresUtc, LastAttemptUtc, FailureKind, CompletedUtc FROM NotificationLog ORDER BY Id DESC LIMIT @limit;";
            cmd.Parameters.AddWithValue("limit", limit);
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) list.Add(ReadNotification(reader));
        }
        return list;
    }

    public IEnumerable<NotificationRecord> GetPendingNotifications(DateTime dueUtc, int limit)
    {
        var list = new List<NotificationRecord>();
        if (!IsAvailable) return list;
        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"SELECT Id, TimestampUtc, RuleKey, Subject, Channel, Status, Error, Recipients, Body, AttemptCount, NextAttemptUtc, IdempotencyKey, LeaseOwner, LeaseExpiresUtc, LastAttemptUtc, FailureKind, CompletedUtc
FROM NotificationLog
WHERE Status='Pending' AND (NextAttemptUtc IS NULL OR NextAttemptUtc <= @due)
ORDER BY Id LIMIT @limit;";
            cmd.Parameters.AddWithValue("due", dueUtc);
            cmd.Parameters.AddWithValue("limit", limit);
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) list.Add(ReadNotification(reader));
        }
        return list;
    }

    private static NotificationRecord ReadNotification(NpgsqlDataReader reader) => new()
    {
        Id = reader.GetInt32(0),
        TimestampUtc = reader.GetDateTime(1),
        RuleKey = reader.GetString(2),
        Subject = reader.GetString(3),
        Channel = reader.GetString(4),
        Status = reader.GetString(5),
        Error = reader.IsDBNull(6) ? null : reader.GetString(6),
        Recipients = reader.IsDBNull(7) ? "" : reader.GetString(7),
        Body = reader.IsDBNull(8) ? "" : reader.GetString(8),
        AttemptCount = reader.IsDBNull(9) ? 0 : reader.GetInt32(9),
        NextAttemptUtc = reader.IsDBNull(10) ? null : reader.GetDateTime(10),
        IdempotencyKey = reader.IsDBNull(11) ? "" : reader.GetString(11),
        LeaseOwner = reader.IsDBNull(12) ? null : reader.GetString(12),
        LeaseExpiresUtc = reader.IsDBNull(13) ? null : reader.GetDateTime(13),
        LastAttemptUtc = reader.IsDBNull(14) ? null : reader.GetDateTime(14),
        FailureKind = reader.IsDBNull(15) ? null : reader.GetString(15),
        CompletedUtc = reader.IsDBNull(16) ? null : reader.GetDateTime(16)
    };

    public int SaveNotification(NotificationRecord record)
    {
        if (!IsAvailable) return -1;
        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            ConfigureNotificationInsert(cmd, record);
            return Convert.ToInt32(cmd.ExecuteScalar());
        }
    }

    public bool UpdateNotificationStatus(NotificationRecord record)
    {
        if (!IsAvailable) return false;
        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"UPDATE NotificationLog SET
Status=@status, Error=@error, AttemptCount=@attempts, NextAttemptUtc=@next,
IdempotencyKey=@idem, LeaseOwner=@owner, LeaseExpiresUtc=@lease,
LastAttemptUtc=@last, FailureKind=@failure, CompletedUtc=@completed
WHERE Id=@id;";
            AddNotificationStateParameters(cmd, record);
            cmd.Parameters.AddWithValue("id", record.Id);
            return cmd.ExecuteNonQuery() > 0;
        }
    }

    public NotificationEnqueueResult EnqueueNotification(NotificationRecord record, DateTime dedupeSinceUtc)
    {
        if (!IsAvailable) return new NotificationEnqueueResult(-1, false);
        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var tx = conn.BeginTransaction();
            try
            {
                using (var gate = conn.CreateCommand())
                {
                    gate.Transaction = tx;
                    gate.CommandText = "SELECT pg_advisory_xact_lock(hashtext(@key)::bigint);";
                    gate.Parameters.AddWithValue("key", record.IdempotencyKey ?? "");
                    gate.ExecuteNonQuery();
                }
                using (var existing = conn.CreateCommand())
                {
                    existing.Transaction = tx;
                    existing.CommandText = @"SELECT Id FROM NotificationLog
WHERE IdempotencyKey=@idem AND
      (Status IN ('Pending','Processing') OR TimestampUtc >= @since)
ORDER BY Id DESC LIMIT 1;";
                    existing.Parameters.AddWithValue("idem", record.IdempotencyKey ?? "");
                    existing.Parameters.AddWithValue("since", dedupeSinceUtc);
                    object? id = existing.ExecuteScalar();
                    if (id != null && id != DBNull.Value)
                    {
                        tx.Commit();
                        return new NotificationEnqueueResult(Convert.ToInt32(id), false);
                    }
                }
                using var insert = conn.CreateCommand();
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
        if (!IsAvailable || limit <= 0) return result;
        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var tx = conn.BeginTransaction();
            try
            {
                var candidates = new List<NotificationRecord>();
                using (var select = conn.CreateCommand())
                {
                    select.Transaction = tx;
                    string idPredicate = onlyId.HasValue ? "Id=@id AND " : "";
                    select.CommandText = $@"SELECT Id, TimestampUtc, RuleKey, Subject, Channel, Status, Error, Recipients, Body, AttemptCount, NextAttemptUtc, IdempotencyKey, LeaseOwner, LeaseExpiresUtc, LastAttemptUtc, FailureKind, CompletedUtc
FROM NotificationLog
WHERE {idPredicate}(
    (Status='Pending' AND (NextAttemptUtc IS NULL OR NextAttemptUtc <= @now)) OR
    (Status='Processing' AND LeaseExpiresUtc IS NOT NULL AND LeaseExpiresUtc <= @now))
ORDER BY Id LIMIT @limit FOR UPDATE SKIP LOCKED;";
                    if (onlyId.HasValue)
                        select.Parameters.AddWithValue("id", onlyId.Value);
                    select.Parameters.AddWithValue("now", nowUtc);
                    select.Parameters.AddWithValue("limit", limit);
                    using var reader = select.ExecuteReader();
                    while (reader.Read()) candidates.Add(ReadNotification(reader));
                }

                foreach (var row in candidates)
                {
                    bool recovered = string.Equals(row.Status, "Processing", StringComparison.OrdinalIgnoreCase);
                    using var update = conn.CreateCommand();
                    update.Transaction = tx;
                    update.CommandText = @"UPDATE NotificationLog SET
Status='Processing', LeaseOwner=@owner, LeaseExpiresUtc=@lease,
LastAttemptUtc=@now, NextAttemptUtc=NULL, AttemptCount=AttemptCount+1
WHERE Id=@id;";
                    update.Parameters.AddWithValue("owner", leaseOwner);
                    update.Parameters.AddWithValue("lease", leaseExpiresUtc);
                    update.Parameters.AddWithValue("now", nowUtc);
                    update.Parameters.AddWithValue("id", row.Id);
                    update.ExecuteNonQuery();
                    row.Status = "Processing";
                    row.LeaseOwner = leaseOwner;
                    row.LeaseExpiresUtc = leaseExpiresUtc;
                    row.LastAttemptUtc = nowUtc;
                    row.NextAttemptUtc = null;
                    row.AttemptCount++;
                    row.LeaseRecovered = recovered;
                    result.Add(row);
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
        if (!IsAvailable) return false;
        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var tx = conn.BeginTransaction();
            try
            {
                using var update = conn.CreateCommand();
                update.Transaction = tx;
                update.CommandText = @"UPDATE NotificationLog SET
Status=@status, Error=@error, AttemptCount=@attempts, NextAttemptUtc=@next,
IdempotencyKey=@idem, LeaseOwner=NULL, LeaseExpiresUtc=NULL,
LastAttemptUtc=@last, FailureKind=@failure, CompletedUtc=@completed
WHERE Id=@id AND Status='Processing' AND LeaseOwner=@leaseOwner;";
                AddNotificationStateParameters(update, record);
                update.Parameters.AddWithValue("id", record.Id);
                update.Parameters.AddWithValue("leaseOwner", leaseOwner);
                if (update.ExecuteNonQuery() == 0)
                {
                    tx.Rollback();
                    return false;
                }

                using var audit = conn.CreateCommand();
                audit.Transaction = tx;
                audit.CommandText = @"INSERT INTO NotificationDeliveryAttempts
(NotificationId, AttemptNumber, StartedUtc, CompletedUtc, WorkerId, Outcome, FailureKind, Error, LeaseRecovered)
VALUES (@notification,@attempt,@started,@completed,@worker,@outcome,@failure,@error,@recovered);";
                audit.Parameters.AddWithValue("notification", attempt.NotificationId);
                audit.Parameters.AddWithValue("attempt", attempt.AttemptNumber);
                audit.Parameters.AddWithValue("started", attempt.StartedUtc);
                audit.Parameters.AddWithValue("completed", attempt.CompletedUtc);
                audit.Parameters.AddWithValue("worker", attempt.WorkerId);
                audit.Parameters.AddWithValue("outcome", attempt.Outcome);
                audit.Parameters.Add("failure", NpgsqlDbType.Varchar).Value = (object?)attempt.FailureKind ?? DBNull.Value;
                audit.Parameters.Add("error", NpgsqlDbType.Text).Value = (object?)attempt.Error ?? DBNull.Value;
                audit.Parameters.AddWithValue("recovered", attempt.LeaseRecovered);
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
        if (!IsAvailable) return list;
        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"SELECT Id, NotificationId, AttemptNumber, StartedUtc, CompletedUtc,
WorkerId, Outcome, FailureKind, Error, LeaseRecovered
FROM NotificationDeliveryAttempts WHERE NotificationId=@id ORDER BY Id DESC LIMIT @limit;";
            cmd.Parameters.AddWithValue("id", notificationId);
            cmd.Parameters.AddWithValue("limit", limit);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new NotificationDeliveryAttempt
                {
                    Id = reader.GetInt32(0),
                    NotificationId = reader.GetInt32(1),
                    AttemptNumber = reader.GetInt32(2),
                    StartedUtc = reader.GetDateTime(3),
                    CompletedUtc = reader.GetDateTime(4),
                    WorkerId = reader.GetString(5),
                    Outcome = reader.GetString(6),
                    FailureKind = reader.IsDBNull(7) ? null : reader.GetString(7),
                    Error = reader.IsDBNull(8) ? null : reader.GetString(8),
                    LeaseRecovered = reader.GetBoolean(9)
                });
            }
        }
        return list;
    }

    private static void ConfigureNotificationInsert(NpgsqlCommand cmd, NotificationRecord record)
    {
        cmd.CommandText = @"INSERT INTO NotificationLog
(TimestampUtc, RuleKey, Subject, Channel, Status, Error, Recipients, Body,
 AttemptCount, NextAttemptUtc, IdempotencyKey, LeaseOwner, LeaseExpiresUtc,
 LastAttemptUtc, FailureKind, CompletedUtc)
VALUES (@ts,@key,@subject,@channel,@status,@error,@recipients,@body,
 @attempts,@next,@idem,@owner,@lease,@last,@failure,@completed)
RETURNING Id;";
        cmd.Parameters.AddWithValue("ts", record.TimestampUtc);
        cmd.Parameters.AddWithValue("key", record.RuleKey);
        cmd.Parameters.AddWithValue("subject", record.Subject);
        cmd.Parameters.AddWithValue("channel", record.Channel);
        AddNotificationStateParameters(cmd, record);
        cmd.Parameters.AddWithValue("recipients", record.Recipients ?? "");
        cmd.Parameters.AddWithValue("body", record.Body ?? "");
    }

    private static void AddNotificationStateParameters(NpgsqlCommand cmd, NotificationRecord record)
    {
        cmd.Parameters.AddWithValue("status", record.Status);
        cmd.Parameters.Add("error", NpgsqlDbType.Text).Value = (object?)record.Error ?? DBNull.Value;
        cmd.Parameters.AddWithValue("attempts", record.AttemptCount);
        cmd.Parameters.Add("next", NpgsqlDbType.TimestampTz).Value = (object?)record.NextAttemptUtc ?? DBNull.Value;
        cmd.Parameters.AddWithValue("idem", record.IdempotencyKey ?? "");
        cmd.Parameters.Add("owner", NpgsqlDbType.Varchar).Value = (object?)record.LeaseOwner ?? DBNull.Value;
        cmd.Parameters.Add("lease", NpgsqlDbType.TimestampTz).Value = (object?)record.LeaseExpiresUtc ?? DBNull.Value;
        cmd.Parameters.Add("last", NpgsqlDbType.TimestampTz).Value = (object?)record.LastAttemptUtc ?? DBNull.Value;
        cmd.Parameters.Add("failure", NpgsqlDbType.Varchar).Value = (object?)record.FailureKind ?? DBNull.Value;
        cmd.Parameters.Add("completed", NpgsqlDbType.TimestampTz).Value = (object?)record.CompletedUtc ?? DBNull.Value;
    }

    public IEnumerable<Credential> GetCredentials()
    {
        var list = new List<Credential>();
        if (!IsAvailable) return list;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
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
        if (!IsAvailable || string.IsNullOrWhiteSpace(credentialId)) return null;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT Id, CredentialId, Type, PersonId, Status, ValidFrom, ValidTo, Notes, CreatedUtc FROM Credentials WHERE LOWER(CredentialId) = LOWER(@cid) LIMIT 1;";
            cmd.Parameters.AddWithValue("cid", credentialId.Trim());

            using var reader = cmd.ExecuteReader();
            return reader.Read() ? ReadCredential(reader) : null;
        }
    }

    private static Credential ReadCredential(NpgsqlDataReader reader) => new()
    {
        Id = reader.GetInt32(0),
        CredentialId = reader.GetString(1),
        Type = reader.GetString(2),
        PersonId = reader.IsDBNull(3) ? null : reader.GetInt32(3),
        Status = reader.GetString(4),
        ValidFrom = reader.GetDateTime(5),
        ValidTo = reader.GetDateTime(6),
        Notes = reader.GetString(7),
        CreatedUtc = reader.GetDateTime(8)
    };

    public int SaveCredential(Credential credential)
    {
        if (!IsAvailable) return -1;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();

            if (credential.Id <= 0)
            {
                cmd.CommandText = @"
INSERT INTO Credentials (CredentialId, Type, PersonId, Status, ValidFrom, ValidTo, Notes, CreatedUtc)
VALUES (@cid, @type, @pid, @status, @from, @to, @notes, @created)
RETURNING Id;";
                cmd.Parameters.AddWithValue("created", credential.CreatedUtc);
            }
            else
            {
                cmd.CommandText = @"
UPDATE Credentials SET
    CredentialId = @cid, Type = @type, PersonId = @pid,
    Status = @status, ValidFrom = @from, ValidTo = @to, Notes = @notes
WHERE Id = @id
RETURNING Id;";
                cmd.Parameters.AddWithValue("id", credential.Id);
            }

            cmd.Parameters.AddWithValue("cid", credential.CredentialId);
            cmd.Parameters.AddWithValue("type", credential.Type);
            cmd.Parameters.AddWithValue("pid", (object?)credential.PersonId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("status", credential.Status);
            cmd.Parameters.AddWithValue("from", credential.ValidFrom);
            cmd.Parameters.AddWithValue("to", credential.ValidTo);
            cmd.Parameters.AddWithValue("notes", credential.Notes ?? "");

            var result = cmd.ExecuteScalar();
            return result == null ? -1 : Convert.ToInt32(result);
        }
    }

    public void DeleteCredential(int id)
    {
        if (!IsAvailable) return;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM Credentials WHERE Id = @id;";
            cmd.Parameters.AddWithValue("id", id);
            cmd.ExecuteNonQuery();
        }
    }

    public IEnumerable<UnknownPerson> GetUnknownPersons()
    {
        var list = new List<UnknownPerson>();
        if (!IsAvailable) return list;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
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
        if (!IsAvailable) return null;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT Id, FirstSeenUtc, LastSeenUtc, SeenCount, BestSnapshotFile, CameraId, Status, Note, ReviewedBy, ReviewedUtc, EnrolledPersonId, EvidenceExpiredUtc FROM UnknownPersons WHERE Id = @id;";
            cmd.Parameters.AddWithValue("id", id);

            using var reader = cmd.ExecuteReader();
            return reader.Read() ? ReadUnknownPerson(reader) : null;
        }
    }

    private static UnknownPerson ReadUnknownPerson(NpgsqlDataReader reader) => new()
    {
        Id = reader.GetInt32(0),
        FirstSeenUtc = reader.GetDateTime(1),
        LastSeenUtc = reader.GetDateTime(2),
        SeenCount = reader.GetInt32(3),
        BestSnapshotFile = reader.GetString(4),
        CameraId = reader.GetString(5),
        Status = reader.GetString(6),
        Note = reader.GetString(7),
        ReviewedBy = reader.IsDBNull(8) ? null : reader.GetString(8),
        ReviewedUtc = reader.IsDBNull(9) ? null : reader.GetDateTime(9),
        EnrolledPersonId = reader.IsDBNull(10) ? null : reader.GetInt32(10),
        EvidenceExpiredUtc = reader.IsDBNull(11) ? null : reader.GetDateTime(11)
    };

    public int SaveUnknownPerson(UnknownPerson unknownPerson)
    {
        if (!IsAvailable) return -1;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();

            if (unknownPerson.Id <= 0)
            {
                cmd.CommandText = @"
INSERT INTO UnknownPersons (FirstSeenUtc, LastSeenUtc, SeenCount, BestSnapshotFile, CameraId, Status, Note, ReviewedBy, ReviewedUtc, EnrolledPersonId)
VALUES (@first, @last, @count, @snap, @camera, @status, @note, @by, @reviewed, @personId)
RETURNING Id;";
            }
            else
            {
                cmd.CommandText = @"
UPDATE UnknownPersons SET
    FirstSeenUtc = @first, LastSeenUtc = @last, SeenCount = @count,
    BestSnapshotFile = @snap, CameraId = @camera, Status = @status,
    Note = @note, ReviewedBy = @by, ReviewedUtc = @reviewed,
    EnrolledPersonId = @personId
WHERE Id = @id
RETURNING Id;";
                cmd.Parameters.AddWithValue("id", unknownPerson.Id);
            }

            cmd.Parameters.AddWithValue("first", unknownPerson.FirstSeenUtc);
            cmd.Parameters.AddWithValue("last", unknownPerson.LastSeenUtc);
            cmd.Parameters.AddWithValue("count", unknownPerson.SeenCount);
            cmd.Parameters.AddWithValue("snap", unknownPerson.BestSnapshotFile ?? "");
            cmd.Parameters.AddWithValue("camera", unknownPerson.CameraId ?? "");
            cmd.Parameters.AddWithValue("status", unknownPerson.Status);
            cmd.Parameters.AddWithValue("note", unknownPerson.Note ?? "");
            cmd.Parameters.AddWithValue("by", (object?)unknownPerson.ReviewedBy ?? DBNull.Value);
            cmd.Parameters.AddWithValue("reviewed", (object?)unknownPerson.ReviewedUtc ?? DBNull.Value);
            cmd.Parameters.AddWithValue("personId", (object?)unknownPerson.EnrolledPersonId ?? DBNull.Value);

            var result = cmd.ExecuteScalar();
            return result == null ? -1 : Convert.ToInt32(result);
        }
    }

    public IEnumerable<PlateWatchEntry> GetPlateWatchEntries()
    {
        var list = new List<PlateWatchEntry>();
        if (!IsAvailable) return list;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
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
                    CreatedUtc = reader.GetDateTime(6)
                });
            }
        }
        return list;
    }

    public int SavePlateWatchEntry(PlateWatchEntry entry)
    {
        if (!IsAvailable) return -1;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();

            if (entry.Id <= 0)
            {
                cmd.CommandText = @"
INSERT INTO PlateWatchlist (Plate, PlateKey, Category, Notes, CreatedBy, CreatedUtc)
VALUES (@plate, @key, @category, @notes, @by, @created)
RETURNING Id;";
            }
            else
            {
                cmd.CommandText = @"
UPDATE PlateWatchlist SET
    Plate = @plate, PlateKey = @key, Category = @category,
    Notes = @notes, CreatedBy = @by, CreatedUtc = @created
WHERE Id = @id
RETURNING Id;";
                cmd.Parameters.AddWithValue("id", entry.Id);
            }

            cmd.Parameters.AddWithValue("plate", entry.Plate ?? "");
            cmd.Parameters.AddWithValue("key", entry.PlateKey ?? "");
            cmd.Parameters.AddWithValue("category", entry.Category ?? "Blacklist");
            cmd.Parameters.AddWithValue("notes", (object?)entry.Notes ?? DBNull.Value);
            cmd.Parameters.AddWithValue("by", entry.CreatedBy ?? "");
            cmd.Parameters.AddWithValue("created", entry.CreatedUtc);

            var result = cmd.ExecuteScalar();
            return result == null ? -1 : Convert.ToInt32(result);
        }
    }

    public bool DeletePlateWatchEntry(int id)
    {
        if (!IsAvailable) return false;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM PlateWatchlist WHERE Id = @id;";
            cmd.Parameters.AddWithValue("id", id);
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
        if (!IsAvailable) return list;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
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
        if (!IsAvailable || id <= 0) return null;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $@"
SELECT {RegisteredVehicleSelectColumns}
FROM RegisteredVehicles
WHERE Id = @id;";
            cmd.Parameters.AddWithValue("id", id);

            using var reader = cmd.ExecuteReader();
            return reader.Read() ? ReadRegisteredVehicle(reader) : null;
        }
    }

    public RegisteredVehicle? GetRegisteredVehicleByPlateKey(string plateKey)
    {
        if (!IsAvailable || string.IsNullOrWhiteSpace(plateKey))
            return null;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $@"
SELECT {RegisteredVehicleSelectColumns}
FROM RegisteredVehicles
WHERE PlateKey = @key;";
            cmd.Parameters.AddWithValue("key", plateKey);

            using var reader = cmd.ExecuteReader();
            return reader.Read() ? ReadRegisteredVehicle(reader) : null;
        }
    }

    public int SaveRegisteredVehicle(RegisteredVehicle vehicle)
    {
        if (!IsAvailable) return -1;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();

            if (vehicle.Id <= 0)
            {
                cmd.CommandText = @"
INSERT INTO RegisteredVehicles (
    Plate, PlateKey, OwnershipType, OwnerPersonId, Department,
    VehicleType, MakeModel, Color, RegistrationNumber,
    ValidFromUtc, ValidUntilUtc, Status, SecurityCategory,
    AllowedGates, Notes, CreatedBy, CreatedUtc, UpdatedBy, UpdatedUtc)
VALUES (
    @plate, @key, @ownership, @owner, @department,
    @type, @make, @color, @registration,
    @validFrom, @validUntil, @status, @security,
    @gates, @notes, @createdBy, @created, @updatedBy, @updated)
RETURNING Id;";
            }
            else
            {
                cmd.CommandText = @"
UPDATE RegisteredVehicles SET
    Plate = @plate,
    PlateKey = @key,
    OwnershipType = @ownership,
    OwnerPersonId = @owner,
    Department = @department,
    VehicleType = @type,
    MakeModel = @make,
    Color = @color,
    RegistrationNumber = @registration,
    ValidFromUtc = @validFrom,
    ValidUntilUtc = @validUntil,
    Status = @status,
    SecurityCategory = @security,
    AllowedGates = @gates,
    Notes = @notes,
    UpdatedBy = @updatedBy,
    UpdatedUtc = @updated
WHERE Id = @id
RETURNING Id;";
                cmd.Parameters.AddWithValue("id", vehicle.Id);
            }

            cmd.Parameters.AddWithValue("plate", vehicle.Plate ?? "");
            cmd.Parameters.AddWithValue("key", vehicle.PlateKey ?? "");
            cmd.Parameters.AddWithValue("ownership", vehicle.OwnershipType ?? "University");
            cmd.Parameters.AddWithValue("owner", (object?)vehicle.OwnerPersonId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("department", vehicle.Department ?? "");
            cmd.Parameters.AddWithValue("type", vehicle.VehicleType ?? "Car");
            cmd.Parameters.AddWithValue("make", vehicle.MakeModel ?? "");
            cmd.Parameters.AddWithValue("color", vehicle.Color ?? "");
            cmd.Parameters.AddWithValue("registration", vehicle.RegistrationNumber ?? "");
            cmd.Parameters.AddWithValue("validFrom", vehicle.ValidFromUtc);
            cmd.Parameters.AddWithValue("validUntil", vehicle.ValidUntilUtc);
            cmd.Parameters.AddWithValue("status", vehicle.Status ?? "Active");
            cmd.Parameters.AddWithValue("security", vehicle.SecurityCategory ?? "Normal");
            cmd.Parameters.AddWithValue("gates", vehicle.AllowedGates ?? "");
            cmd.Parameters.AddWithValue("notes", vehicle.Notes ?? "");

            if (vehicle.Id <= 0)
            {
                cmd.Parameters.AddWithValue("createdBy", vehicle.CreatedBy ?? "");
                cmd.Parameters.AddWithValue("created", vehicle.CreatedUtc);
            }

            cmd.Parameters.AddWithValue("updatedBy", vehicle.UpdatedBy ?? "");
            cmd.Parameters.AddWithValue("updated", vehicle.UpdatedUtc);

            var result = cmd.ExecuteScalar();
            return result == null ? -1 : Convert.ToInt32(result);
        }
    }

    private static RegisteredVehicle ReadRegisteredVehicle(
        NpgsqlDataReader reader) =>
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
            ValidFromUtc = reader.GetDateTime(10),
            ValidUntilUtc = reader.GetDateTime(11),
            Status = reader.GetString(12),
            SecurityCategory = reader.GetString(13),
            AllowedGates = reader.GetString(14),
            Notes = reader.GetString(15),
            CreatedBy = reader.GetString(16),
            CreatedUtc = reader.GetDateTime(17),
            UpdatedBy = reader.GetString(18),
            UpdatedUtc = reader.GetDateTime(19)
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
        if (!IsAvailable) return list;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"SELECT {VisitorSelectColumns} FROM Visitors ORDER BY Id DESC;";
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) list.Add(ReadVisitor(reader));
        }
        return list;
    }

    public Visitor? GetVisitorById(int id)
    {
        if (!IsAvailable || id <= 0) return null;
        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"SELECT {VisitorSelectColumns} FROM Visitors WHERE Id=@id LIMIT 1;";
            cmd.Parameters.AddWithValue("id", id);
            using var reader = cmd.ExecuteReader();
            return reader.Read() ? ReadVisitor(reader) : null;
        }
    }

    public Visitor? GetVisitorByPassCode(string passCode)
    {
        if (!IsAvailable || string.IsNullOrWhiteSpace(passCode)) return null;
        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"SELECT {VisitorSelectColumns} FROM Visitors WHERE UPPER(PassCode)=UPPER(@code) LIMIT 1;";
            cmd.Parameters.AddWithValue("code", passCode.Trim());
            using var reader = cmd.ExecuteReader();
            return reader.Read() ? ReadVisitor(reader) : null;
        }
    }

    public int SaveVisitor(Visitor visitor)
    {
        if (!IsAvailable) return -1;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var tx = conn.BeginTransaction();
            try
            {
                if (visitor.Id <= 0)
                {
                    using var claim = conn.CreateCommand();
                    claim.Transaction = tx;
                    claim.CommandText = "SELECT pg_advisory_xact_lock(hashtext(UPPER(TRIM(@cnic))));";
                    claim.Parameters.AddWithValue("cnic", visitor.Cnic);
                    claim.ExecuteNonQuery();

                    using var duplicate = conn.CreateCommand();
                    duplicate.Transaction = tx;
                    duplicate.CommandText = @"
SELECT Id FROM Visitors
WHERE UPPER(TRIM(Cnic))=UPPER(TRIM(@cnic))
  AND Status NOT IN ('Checked Out','Rejected','Cancelled')
LIMIT 1;";
                    duplicate.Parameters.AddWithValue("cnic", visitor.Cnic);
                    if (duplicate.ExecuteScalar() != null) { tx.Rollback(); return -1; }
                }

                using var cmd = conn.CreateCommand();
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
    @pass, @passCode, @passType, @passStatus, @approval,
    @name, @cnic, @phone, @org, @purpose,
    @hostPersonId, @hostReg, @host, @hostDept,
    @dest, @area, @gate, @status, @hours,
    @expected, @validFrom, @checkin, @checkout, @validUntil,
    @approvedBy, @approvedUtc, @rejectedBy, @rejectedUtc, @revokedBy, @revokedUtc,
    @note, 1, @created)
RETURNING Id;";
                }
                else
                {
                    cmd.CommandText = @"
UPDATE Visitors SET
    PassId=@pass, PassCode=@passCode, PassType=@passType,
    PassStatus=@passStatus, ApprovalStatus=@approval,
    Name=@name, Cnic=@cnic, Phone=@phone, Organization=@org, Purpose=@purpose,
    HostPersonId=@hostPersonId, HostRegistrationNo=@hostReg, HostName=@host,
    HostDepartment=@hostDept, Destination=@dest, AllowedArea=@area, Gate=@gate,
    Status=@status, ValidHours=@hours, ExpectedAtUtc=@expected,
    ValidFromUtc=@validFrom, CheckInUtc=@checkin, CheckOutUtc=@checkout,
    ValidUntilUtc=@validUntil, ApprovedBy=@approvedBy, ApprovedUtc=@approvedUtc,
    RejectedBy=@rejectedBy, RejectedUtc=@rejectedUtc,
    RevokedBy=@revokedBy, RevokedUtc=@revokedUtc, DecisionNote=@note,
    Version=Version+1
WHERE Id=@id AND Version=@version
RETURNING Id;";
                    cmd.Parameters.AddWithValue("id", visitor.Id);
                    cmd.Parameters.AddWithValue("version", visitor.Version);
                }

                AddVisitorParameters(cmd, visitor);
                object? result = cmd.ExecuteScalar();
                int id = result == null ? -1 : Convert.ToInt32(result);
                if (id <= 0) { tx.Rollback(); return -1; }
                tx.Commit();
                return id;
            }
            catch (PostgresException ex) when (ex.SqlState is "23505" or "40001" or "40P01")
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
        if (!IsAvailable || visitor.Id <= 0 ||
            string.IsNullOrWhiteSpace(correlation.ReplayKey))
            return new(-1, false);

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var tx = conn.BeginTransaction();
            try
            {
                using (var replay = conn.CreateCommand())
                {
                    replay.Transaction = tx;
                    replay.CommandText = @"
SELECT c.AccessLogId
FROM AccessCorrelations c
JOIN AccessLogs a ON a.Id = c.AccessLogId
WHERE c.ReplayKey = @key
   OR (c.CredentialReference = @credential AND c.AccessPointId = @point
       AND LOWER(a.Direction) = LOWER(@direction)
       AND a.IsSimulated = @simulated
       AND c.StartedUtc >= @since)
ORDER BY c.StartedUtc DESC LIMIT 1;";
                    replay.Parameters.AddWithValue("key", correlation.ReplayKey);
                    replay.Parameters.AddWithValue("credential", correlation.CredentialReference ?? "");
                    replay.Parameters.AddWithValue("point", correlation.AccessPointId);
                    replay.Parameters.AddWithValue("direction", log.Direction);
                    replay.Parameters.AddWithValue("simulated", log.IsSimulated);
                    replay.Parameters.AddWithValue("since", log.TimestampUtc.AddSeconds(-3));
                    object? existing = replay.ExecuteScalar();
                    if (existing != null && existing != DBNull.Value)
                    {
                        tx.Commit();
                        return new(Convert.ToInt32(existing), false);
                    }
                }

                using (var update = conn.CreateCommand())
                {
                    update.Transaction = tx;
                    update.CommandText = @"
UPDATE Visitors SET
    PassId=@pass, PassCode=@passCode, PassType=@passType,
    PassStatus=@passStatus, ApprovalStatus=@approval,
    Name=@name, Cnic=@cnic, Phone=@phone, Organization=@org, Purpose=@purpose,
    HostPersonId=@hostPersonId, HostRegistrationNo=@hostReg, HostName=@host,
    HostDepartment=@hostDept, Destination=@dest, AllowedArea=@area, Gate=@gate,
    Status=@status, ValidHours=@hours, ExpectedAtUtc=@expected,
    ValidFromUtc=@validFrom, CheckInUtc=@checkin, CheckOutUtc=@checkout,
    ValidUntilUtc=@validUntil, ApprovedBy=@approvedBy, ApprovedUtc=@approvedUtc,
    RejectedBy=@rejectedBy, RejectedUtc=@rejectedUtc,
    RevokedBy=@revokedBy, RevokedUtc=@revokedUtc, DecisionNote=@note,
    Version=Version+1
WHERE Id=@id AND Version=@version;";
                    update.Parameters.AddWithValue("id", visitor.Id);
                    update.Parameters.AddWithValue("version", visitor.Version);
                    AddVisitorParameters(update, visitor);
                    if (update.ExecuteNonQuery() != 1)
                    {
                        tx.Rollback();
                        return new(-1, false);
                    }
                }

                int accessId;
                using (var access = conn.CreateCommand())
                {
                    access.Transaction = tx;
                    access.CommandText = @"
INSERT INTO AccessLogs (TimestampUtc, PersonId, UnknownPersonId, CameraId, Similarity, IsMatch, Direction, LivenessVerified, LivenessScore, Decision, Category, ClipFile, EventClassification, VerificationLevel, RelatedEventId, IsSimulated, SnapshotFile)
VALUES (@ts, @pid, @uid, @cam, @simil, @match, @dir, @live, @score, @dec, @cat, @clip, @cls, @ver, @rel, @sim, @snap)
RETURNING Id;";
                    AddAccessLogParameters(access, log);
                    accessId = Convert.ToInt32(access.ExecuteScalar());
                }

                using (var corr = conn.CreateCommand())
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
(@access, @key, @credential, @person, @visitor, @point,
 @required, @state, @started, @expires, @completed,
 @observation, @facePerson, @faceCamera, @reason, @version,
 @controller, @doorState, @doorToken,
 @claimed, @doorCompleted, @doorError);";
                    AddCorrelationParameters(corr, accessId, correlation);
                    corr.ExecuteNonQuery();
                }

                tx.Commit();
                return new(accessId, true);
            }
            catch (PostgresException ex) when (ex.SqlState is "23505" or "40001" or "40P01")
            {
                try { tx.Rollback(); } catch { }
                _logger.LogWarning(ex,
                    "Visitor gate transaction rejected by replay/concurrency protection.");
                return new(-1, false);
            }
        }
    }

    private static void AddVisitorParameters(NpgsqlCommand cmd, Visitor visitor)
    {
        cmd.Parameters.AddWithValue("pass", visitor.PassId);
        cmd.Parameters.AddWithValue("passCode", visitor.PassCode ?? "");
        cmd.Parameters.AddWithValue("passType", visitor.PassType ?? "Barcode");
        cmd.Parameters.AddWithValue("passStatus", visitor.PassStatus);
        cmd.Parameters.AddWithValue("approval", visitor.ApprovalStatus);
        cmd.Parameters.AddWithValue("name", visitor.Name);
        cmd.Parameters.AddWithValue("cnic", visitor.Cnic);
        cmd.Parameters.AddWithValue("phone", visitor.Phone ?? "");
        cmd.Parameters.AddWithValue("org", visitor.Organization ?? "");
        cmd.Parameters.AddWithValue("purpose", visitor.Purpose ?? "");
        cmd.Parameters.AddWithValue("hostPersonId", NpgsqlDbType.Integer, (object?)visitor.HostPersonId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("hostReg", visitor.HostRegistrationNo ?? "");
        cmd.Parameters.AddWithValue("host", visitor.HostName ?? "");
        cmd.Parameters.AddWithValue("hostDept", visitor.HostDepartment ?? "");
        cmd.Parameters.AddWithValue("dest", visitor.Destination ?? "");
        cmd.Parameters.AddWithValue("area", visitor.AllowedArea ?? "");
        cmd.Parameters.AddWithValue("gate", visitor.Gate ?? "");
        cmd.Parameters.AddWithValue("status", visitor.Status);
        cmd.Parameters.AddWithValue("hours", visitor.ValidHours);
        cmd.Parameters.AddWithValue("expected", NpgsqlDbType.TimestampTz, (object?)visitor.ExpectedAtUtc ?? DBNull.Value);
        cmd.Parameters.AddWithValue("validFrom", NpgsqlDbType.TimestampTz, (object?)visitor.ValidFromUtc ?? DBNull.Value);
        cmd.Parameters.AddWithValue("checkin", NpgsqlDbType.TimestampTz, (object?)visitor.CheckInUtc ?? DBNull.Value);
        cmd.Parameters.AddWithValue("checkout", NpgsqlDbType.TimestampTz, (object?)visitor.CheckOutUtc ?? DBNull.Value);
        cmd.Parameters.AddWithValue("validUntil", NpgsqlDbType.TimestampTz, (object?)visitor.ValidUntilUtc ?? DBNull.Value);
        cmd.Parameters.AddWithValue("approvedBy", visitor.ApprovedBy ?? "");
        cmd.Parameters.AddWithValue("approvedUtc", NpgsqlDbType.TimestampTz, (object?)visitor.ApprovedUtc ?? DBNull.Value);
        cmd.Parameters.AddWithValue("rejectedBy", visitor.RejectedBy ?? "");
        cmd.Parameters.AddWithValue("rejectedUtc", NpgsqlDbType.TimestampTz, (object?)visitor.RejectedUtc ?? DBNull.Value);
        cmd.Parameters.AddWithValue("revokedBy", visitor.RevokedBy ?? "");
        cmd.Parameters.AddWithValue("revokedUtc", NpgsqlDbType.TimestampTz, (object?)visitor.RevokedUtc ?? DBNull.Value);
        cmd.Parameters.AddWithValue("note", visitor.DecisionNote ?? "");
        cmd.Parameters.AddWithValue("created", visitor.CreatedUtc);
    }

    private static Visitor ReadVisitor(NpgsqlDataReader reader) => new()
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
        ExpectedAtUtc = reader.IsDBNull(20) ? null : reader.GetDateTime(20).ToUniversalTime(),
        ValidFromUtc = reader.IsDBNull(21) ? null : reader.GetDateTime(21).ToUniversalTime(),
        CheckInUtc = reader.IsDBNull(22) ? null : reader.GetDateTime(22).ToUniversalTime(),
        CheckOutUtc = reader.IsDBNull(23) ? null : reader.GetDateTime(23).ToUniversalTime(),
        ValidUntilUtc = reader.IsDBNull(24) ? null : reader.GetDateTime(24).ToUniversalTime(),
        ApprovedBy = reader.GetString(25),
        ApprovedUtc = reader.IsDBNull(26) ? null : reader.GetDateTime(26).ToUniversalTime(),
        RejectedBy = reader.GetString(27),
        RejectedUtc = reader.IsDBNull(28) ? null : reader.GetDateTime(28).ToUniversalTime(),
        RevokedBy = reader.GetString(29),
        RevokedUtc = reader.IsDBNull(30) ? null : reader.GetDateTime(30).ToUniversalTime(),
        DecisionNote = reader.GetString(31),
        Version = reader.GetInt32(32),
        CreatedUtc = reader.GetDateTime(33).ToUniversalTime()
    };

    public int SaveAuditEntry(AuditEntry entry)
    {
        if (!IsAvailable) return -1;
        AuditText.Bounded(entry);

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
INSERT INTO AuditLogs (TimestampUtc, Username, Action, Target, Details)
VALUES (@ts, @user, @action, @target, @details)
RETURNING Id;";
            cmd.Parameters.AddWithValue("ts", entry.TimestampUtc);
            cmd.Parameters.AddWithValue("user", entry.Username);
            cmd.Parameters.AddWithValue("action", entry.Action);
            cmd.Parameters.AddWithValue("target", entry.Target);
            cmd.Parameters.AddWithValue("details", entry.Details);

            return Convert.ToInt32(cmd.ExecuteScalar());
        }
    }

    public IEnumerable<AuditEntry> GetRecentAuditEntries(int limit)
    {
        var list = new List<AuditEntry>();
        if (!IsAvailable) return list;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
SELECT Id, TimestampUtc, Username, Action, Target, Details
FROM AuditLogs ORDER BY Id DESC LIMIT @limit;";
            cmd.Parameters.AddWithValue("limit", limit);

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new AuditEntry
                {
                    Id = reader.GetInt32(0),
                    TimestampUtc = reader.GetDateTime(1),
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
        GC.SuppressFinalize(this);
    }
}
