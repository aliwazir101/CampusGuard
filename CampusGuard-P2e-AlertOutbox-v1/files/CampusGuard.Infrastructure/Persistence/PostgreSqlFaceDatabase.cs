using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;
using Npgsql;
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
    NextAttemptUtc TIMESTAMPTZ NULL);

CREATE TABLE IF NOT EXISTS DeviceHealth (
    Id SERIAL PRIMARY KEY,
    DeviceId VARCHAR(100) NOT NULL UNIQUE,
    DeviceType VARCHAR(50) NOT NULL,
    IsOnline BOOLEAN NOT NULL,
    Fps FLOAT NULL,
    Resolution VARCHAR(50) NULL,
    LastSeenUtc TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP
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
    Username VARCHAR(100) NOT NULL,
    Action VARCHAR(50) NOT NULL,
    Target VARCHAR(255) NOT NULL DEFAULT '',
    Details VARCHAR(1000) NOT NULL DEFAULT '');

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
    Name VARCHAR(255) NOT NULL,
    Cnic VARCHAR(60) NOT NULL,
    Phone VARCHAR(40) NOT NULL DEFAULT '',
    Organization VARCHAR(255) NOT NULL DEFAULT '',
    Purpose VARCHAR(100) NOT NULL DEFAULT '',
    HostName VARCHAR(255) NOT NULL DEFAULT '',
    HostDepartment VARCHAR(255) NOT NULL DEFAULT '',
    Destination VARCHAR(255) NOT NULL DEFAULT '',
    Gate VARCHAR(100) NOT NULL DEFAULT '',
    Status VARCHAR(20) NOT NULL DEFAULT 'Expected',
    ValidHours INTEGER NOT NULL DEFAULT 4,
    ExpectedAtUtc TIMESTAMP WITH TIME ZONE NULL,
    CheckInUtc TIMESTAMP WITH TIME ZONE NULL,
    CheckOutUtc TIMESTAMP WITH TIME ZONE NULL,
    ValidUntilUtc TIMESTAMP WITH TIME ZONE NULL,
    CreatedUtc TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP);

-- Additive migrations for databases created before these columns
-- existed (CREATE TABLE IF NOT EXISTS does not alter existing tables).
ALTER TABLE AccessLogs ADD COLUMN IF NOT EXISTS Category VARCHAR(20) NOT NULL DEFAULT 'Normal';
ALTER TABLE PlateEvents ADD COLUMN IF NOT EXISTS Direction VARCHAR(10) NOT NULL DEFAULT 'Entry';
ALTER TABLE AccessLogs ADD COLUMN IF NOT EXISTS EventClassification VARCHAR(20) NOT NULL DEFAULT 'Observation';
ALTER TABLE AccessLogs ADD COLUMN IF NOT EXISTS VerificationLevel VARCHAR(20) NOT NULL DEFAULT 'Unverified';
ALTER TABLE Cameras ADD COLUMN IF NOT EXISTS OperationalPurpose VARCHAR(30) NOT NULL DEFAULT 'Observation';
ALTER TABLE Cameras ADD COLUMN IF NOT EXISTS IsEntryExitSource BOOLEAN NOT NULL DEFAULT FALSE;
ALTER TABLE AccessLogs ADD COLUMN IF NOT EXISTS RelatedEventId INTEGER NULL;
ALTER TABLE AccessLogs ADD COLUMN IF NOT EXISTS IsSimulated BOOLEAN NOT NULL DEFAULT FALSE;
ALTER TABLE Cameras ADD COLUMN IF NOT EXISTS AssociatedAccessPointId VARCHAR(100) NOT NULL DEFAULT '';
ALTER TABLE Cameras ADD COLUMN IF NOT EXISTS DoorControllerId VARCHAR(100) NOT NULL DEFAULT '';
ALTER TABLE Cameras ADD COLUMN IF NOT EXISTS RestrictedAreaId INTEGER NULL;
ALTER TABLE AccessLogs ADD COLUMN IF NOT EXISTS SnapshotFile VARCHAR(255) NULL;
ALTER TABLE UnknownPersons ADD COLUMN IF NOT EXISTS CameraId VARCHAR(100) NOT NULL DEFAULT '';
ALTER TABLE UnknownPersons ADD COLUMN IF NOT EXISTS Status VARCHAR(20) NOT NULL DEFAULT 'New';
ALTER TABLE UnknownPersons ADD COLUMN IF NOT EXISTS Note VARCHAR(500) NOT NULL DEFAULT '';
ALTER TABLE UnknownPersons ADD COLUMN IF NOT EXISTS ReviewedBy VARCHAR(100) NULL;
ALTER TABLE UnknownPersons ADD COLUMN IF NOT EXISTS ReviewedUtc TIMESTAMP WITH TIME ZONE NULL;
ALTER TABLE UnknownPersons ADD COLUMN IF NOT EXISTS EnrolledPersonId INTEGER NULL;
ALTER TABLE NotificationLog ADD COLUMN IF NOT EXISTS Recipients TEXT NOT NULL DEFAULT '';
ALTER TABLE NotificationLog ADD COLUMN IF NOT EXISTS Body TEXT NOT NULL DEFAULT '';
ALTER TABLE NotificationLog ADD COLUMN IF NOT EXISTS AttemptCount INTEGER NOT NULL DEFAULT 0;
ALTER TABLE NotificationLog ADD COLUMN IF NOT EXISTS NextAttemptUtc TIMESTAMPTZ NULL;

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
            cmd.CommandText = SchemaSql;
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

    public IEnumerable<AccessLog> GetRecentAccessLogs(int limit)
    {
        var list = new List<AccessLog>();
        if (!IsAvailable) return list;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
SELECT Id, TimestampUtc, PersonId, UnknownPersonId, CameraId, Similarity, IsMatch, Direction, LivenessVerified, LivenessScore, Decision, Category, ClipFile, EventClassification, VerificationLevel, RelatedEventId, IsSimulated, SnapshotFile
FROM AccessLogs ORDER BY Id DESC LIMIT @limit;";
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
                    SnapshotFile = reader.IsDBNull(17) ? null : reader.GetString(17)
                });
            }
        }
        return list;
    }

    public IEnumerable<AccessLog> GetAccessLogsInRange(DateTime fromUtc, DateTime toUtc)
    {
        var list = new List<AccessLog>();
        if (!IsAvailable) return list;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
SELECT Id, TimestampUtc, PersonId, UnknownPersonId, CameraId, Similarity, IsMatch, Direction, LivenessVerified, LivenessScore, Decision, Category, ClipFile, EventClassification, VerificationLevel, RelatedEventId, IsSimulated, SnapshotFile
FROM AccessLogs WHERE TimestampUtc >= @from AND TimestampUtc < @to ORDER BY Id DESC;";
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
                    SnapshotFile = reader.IsDBNull(17) ? null : reader.GetString(17)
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
SELECT Id, TimestampUtc, PlateText, CameraId, Score, Category, Decision, Direction, ClipFile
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
                    ClipFile = reader.IsDBNull(8) ? null : reader.GetString(8)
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
SELECT Id, TimestampUtc, PlateText, CameraId, Score, Category, Decision, Direction, ClipFile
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
                    ClipFile = reader.IsDBNull(8) ? null : reader.GetString(8)
                });
            }
        }
        return list;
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
INSERT INTO PlateEvents (TimestampUtc, PlateText, CameraId, Score, Category, Decision, Direction, ClipFile)
VALUES (@ts, @plate, @cam, @score, @cat, @dec, @dir, @clip)
RETURNING Id;";
            cmd.Parameters.AddWithValue("ts", plateEvent.TimestampUtc);
            cmd.Parameters.AddWithValue("plate", plateEvent.PlateText);
            cmd.Parameters.AddWithValue("cam", plateEvent.CameraId);
            cmd.Parameters.AddWithValue("score", plateEvent.Score);
            cmd.Parameters.AddWithValue("cat", plateEvent.Category);
            cmd.Parameters.AddWithValue("dec", plateEvent.Decision);
            cmd.Parameters.AddWithValue("dir", plateEvent.Direction);
            cmd.Parameters.AddWithValue("clip", (object?)plateEvent.ClipFile ?? DBNull.Value);

            return Convert.ToInt32(cmd.ExecuteScalar());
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
            cmd.CommandText = "SELECT Id, DeviceId, DeviceType, IsOnline, Fps, Resolution, LastSeenUtc FROM DeviceHealth;";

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
                    LastSeenUtc = reader.GetDateTime(6)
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
INSERT INTO DeviceHealth (DeviceId, DeviceType, IsOnline, Fps, Resolution, LastSeenUtc)
VALUES (@devId, @type, @online, @fps, @res, @seen)
ON CONFLICT(DeviceId) DO UPDATE SET
    IsOnline = EXCLUDED.IsOnline,
    Fps = EXCLUDED.Fps,
    Resolution = EXCLUDED.Resolution,
    LastSeenUtc = EXCLUDED.LastSeenUtc;";
            
            cmd.Parameters.AddWithValue("devId", health.DeviceId);
            cmd.Parameters.AddWithValue("type", health.DeviceType);
            cmd.Parameters.AddWithValue("online", health.IsOnline);
            cmd.Parameters.AddWithValue("fps", (object?)health.Fps ?? DBNull.Value);
            cmd.Parameters.AddWithValue("res", (object?)health.Resolution ?? DBNull.Value);
            cmd.Parameters.AddWithValue("seen", health.LastSeenUtc);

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

    public int SaveAlert(Alert alert)
    {
        if (!IsAvailable) return -1;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
INSERT INTO Alerts (TimestampUtc, AlertSource, Message, AlertLevel, IsAcknowledged, AccessLogId)
VALUES (@ts, @src, @msg, @level, @ack, @logId)
RETURNING Id;";
            cmd.Parameters.AddWithValue("ts", alert.TimestampUtc);
            cmd.Parameters.AddWithValue("src", alert.AlertSource);
            cmd.Parameters.AddWithValue("msg", alert.Message);
            cmd.Parameters.AddWithValue("level", alert.AlertLevel);
            cmd.Parameters.AddWithValue("ack", alert.IsAcknowledged);
            cmd.Parameters.AddWithValue("logId", (object?)alert.AccessLogId ?? DBNull.Value);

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
            cmd.CommandText = "SELECT Id, TimestampUtc, AlertSource, Message, AlertLevel, IsAcknowledged, AccessLogId FROM Alerts ORDER BY Id DESC LIMIT @limit;";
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
                    AccessLogId = reader.IsDBNull(6) ? null : reader.GetInt32(6)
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

    public IEnumerable<CameraDevice> GetCameras()
    {
        var list = new List<CameraDevice>();
        if (!IsAvailable) return list;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT Id, Name, Source, Enabled, ShowPreview, Direction, Purpose, OperationalPurpose, IsEntryExitSource, AssociatedAccessPointId, RestrictedAreaId, DoorControllerId FROM Cameras;";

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
                    DoorControllerId = reader.IsDBNull(11) ? "" : reader.GetString(11)
                });
            }
        }
        return list;
    }

    public int SaveCamera(CameraDevice camera)
    {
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
                    SET Name = @name, Source = @source, Enabled = @enabled, ShowPreview = @show, Direction = @dir, Purpose = @pur, OperationalPurpose = @opur, IsEntryExitSource = @eesrc, AssociatedAccessPointId = @assoc, RestrictedAreaId = @raid, DoorControllerId = @door 
                    WHERE Id = @id;";
                cmd.Parameters.AddWithValue("id", camera.Id);
            }
            else
            {
                cmd.CommandText = @"
                    INSERT INTO Cameras (Name, Source, Enabled, ShowPreview, Direction, Purpose, OperationalPurpose, IsEntryExitSource, AssociatedAccessPointId, RestrictedAreaId, DoorControllerId) 
                    VALUES (@name, @source, @enabled, @show, @dir, @pur, @opur, @eesrc, @assoc, @raid, @door)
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
            cmd.CommandText = @"
SELECT Id, TimestampUtc, RuleKey, Subject, Channel, Status, Error, Recipients, Body, AttemptCount, NextAttemptUtc
FROM NotificationLog ORDER BY Id DESC LIMIT @limit;";
            cmd.Parameters.AddWithValue("limit", limit);

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                list.Add(ReadNotification(reader));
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
            cmd.CommandText = @"
SELECT Id, TimestampUtc, RuleKey, Subject, Channel, Status, Error, Recipients, Body, AttemptCount, NextAttemptUtc
FROM NotificationLog
WHERE Status = 'Pending' AND (NextAttemptUtc IS NULL OR NextAttemptUtc <= @due)
ORDER BY Id LIMIT @limit;";
            cmd.Parameters.AddWithValue("due", dueUtc);
            cmd.Parameters.AddWithValue("limit", limit);

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                list.Add(ReadNotification(reader));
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
        NextAttemptUtc = reader.IsDBNull(10) ? null : reader.GetDateTime(10)
    };

    public int SaveNotification(NotificationRecord record)
    {
        if (!IsAvailable) return -1;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
INSERT INTO NotificationLog (TimestampUtc, RuleKey, Subject, Channel, Status, Error, Recipients, Body, AttemptCount, NextAttemptUtc)
VALUES (@ts, @key, @subject, @channel, @status, @error, @recipients, @body, @attempts, @next)
RETURNING Id;";
            cmd.Parameters.AddWithValue("ts", record.TimestampUtc);
            cmd.Parameters.AddWithValue("key", record.RuleKey);
            cmd.Parameters.AddWithValue("subject", record.Subject);
            cmd.Parameters.AddWithValue("channel", record.Channel);
            cmd.Parameters.AddWithValue("status", record.Status);
            cmd.Parameters.AddWithValue("error", (object?)record.Error ?? DBNull.Value);
            cmd.Parameters.AddWithValue("recipients", record.Recipients ?? "");
            cmd.Parameters.AddWithValue("body", record.Body ?? "");
            cmd.Parameters.AddWithValue("attempts", record.AttemptCount);
            cmd.Parameters.AddWithValue("next", (object?)record.NextAttemptUtc ?? DBNull.Value);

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
            cmd.CommandText = @"
UPDATE NotificationLog SET
    Status = @status, Error = @error, AttemptCount = @attempts, NextAttemptUtc = @next
WHERE Id = @id;";
            cmd.Parameters.AddWithValue("status", record.Status);
            cmd.Parameters.AddWithValue("error", (object?)record.Error ?? DBNull.Value);
            cmd.Parameters.AddWithValue("attempts", record.AttemptCount);
            cmd.Parameters.AddWithValue("next", (object?)record.NextAttemptUtc ?? DBNull.Value);
            cmd.Parameters.AddWithValue("id", record.Id);
            return cmd.ExecuteNonQuery() > 0;
        }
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
            cmd.CommandText = "SELECT Id, FirstSeenUtc, LastSeenUtc, SeenCount, BestSnapshotFile, CameraId, Status, Note, ReviewedBy, ReviewedUtc, EnrolledPersonId FROM UnknownPersons ORDER BY Id DESC LIMIT 1000;";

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
            cmd.CommandText = "SELECT Id, FirstSeenUtc, LastSeenUtc, SeenCount, BestSnapshotFile, CameraId, Status, Note, ReviewedBy, ReviewedUtc, EnrolledPersonId FROM UnknownPersons WHERE Id = @id;";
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
        EnrolledPersonId = reader.IsDBNull(10) ? null : reader.GetInt32(10)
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

    public IEnumerable<Visitor> GetVisitors()
    {
        var list = new List<Visitor>();
        if (!IsAvailable) return list;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT Id, PassId, Name, Cnic, Phone, Organization, Purpose, HostName, HostDepartment, Destination, Gate, Status, ValidHours, ExpectedAtUtc, CheckInUtc, CheckOutUtc, ValidUntilUtc, CreatedUtc FROM Visitors ORDER BY Id DESC;";

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new Visitor
                {
                    Id = reader.GetInt32(0),
                    PassId = reader.GetString(1),
                    Name = reader.GetString(2),
                    Cnic = reader.GetString(3),
                    Phone = reader.GetString(4),
                    Organization = reader.GetString(5),
                    Purpose = reader.GetString(6),
                    HostName = reader.GetString(7),
                    HostDepartment = reader.GetString(8),
                    Destination = reader.GetString(9),
                    Gate = reader.GetString(10),
                    Status = reader.GetString(11),
                    ValidHours = reader.GetInt32(12),
                    ExpectedAtUtc = reader.IsDBNull(13) ? null : reader.GetDateTime(13),
                    CheckInUtc = reader.IsDBNull(14) ? null : reader.GetDateTime(14),
                    CheckOutUtc = reader.IsDBNull(15) ? null : reader.GetDateTime(15),
                    ValidUntilUtc = reader.IsDBNull(16) ? null : reader.GetDateTime(16),
                    CreatedUtc = reader.GetDateTime(17)
                });
            }
        }
        return list;
    }

    public int SaveVisitor(Visitor visitor)
    {
        if (!IsAvailable) return -1;

        lock (_sync)
        {
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();

            if (visitor.Id <= 0)
            {
                cmd.CommandText = @"
INSERT INTO Visitors (PassId, Name, Cnic, Phone, Organization, Purpose, HostName, HostDepartment, Destination, Gate, Status, ValidHours, ExpectedAtUtc, CheckInUtc, CheckOutUtc, ValidUntilUtc, CreatedUtc)
VALUES (@pass, @name, @cnic, @phone, @org, @purpose, @host, @hostDept, @dest, @gate, @status, @hours, @expected, @checkin, @checkout, @validUntil, @created)
RETURNING Id;";
                cmd.Parameters.AddWithValue("created", visitor.CreatedUtc);
            }
            else
            {
                cmd.CommandText = @"
UPDATE Visitors SET
    PassId = @pass, Name = @name, Cnic = @cnic, Phone = @phone,
    Organization = @org, Purpose = @purpose, HostName = @host,
    HostDepartment = @hostDept, Destination = @dest, Gate = @gate,
    Status = @status, ValidHours = @hours, ExpectedAtUtc = @expected,
    CheckInUtc = @checkin, CheckOutUtc = @checkout, ValidUntilUtc = @validUntil
WHERE Id = @id
RETURNING Id;";
                cmd.Parameters.AddWithValue("id", visitor.Id);
            }

            cmd.Parameters.AddWithValue("pass", visitor.PassId);
            cmd.Parameters.AddWithValue("name", visitor.Name);
            cmd.Parameters.AddWithValue("cnic", visitor.Cnic);
            cmd.Parameters.AddWithValue("phone", visitor.Phone ?? "");
            cmd.Parameters.AddWithValue("org", visitor.Organization ?? "");
            cmd.Parameters.AddWithValue("purpose", visitor.Purpose ?? "");
            cmd.Parameters.AddWithValue("host", visitor.HostName ?? "");
            cmd.Parameters.AddWithValue("hostDept", visitor.HostDepartment ?? "");
            cmd.Parameters.AddWithValue("dest", visitor.Destination ?? "");
            cmd.Parameters.AddWithValue("gate", visitor.Gate ?? "");
            cmd.Parameters.AddWithValue("status", visitor.Status);
            cmd.Parameters.AddWithValue("hours", visitor.ValidHours);
            cmd.Parameters.AddWithValue("expected", (object?)visitor.ExpectedAtUtc ?? DBNull.Value);
            cmd.Parameters.AddWithValue("checkin", (object?)visitor.CheckInUtc ?? DBNull.Value);
            cmd.Parameters.AddWithValue("checkout", (object?)visitor.CheckOutUtc ?? DBNull.Value);
            cmd.Parameters.AddWithValue("validUntil", (object?)visitor.ValidUntilUtc ?? DBNull.Value);

            var result = cmd.ExecuteScalar();
            return result == null ? -1 : Convert.ToInt32(result);
        }
    }

    public int SaveAuditEntry(AuditEntry entry)
    {
        if (!IsAvailable) return -1;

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
