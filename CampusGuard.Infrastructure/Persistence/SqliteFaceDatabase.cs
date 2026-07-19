using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using System.Text.Json;

namespace CampusGuard.Infrastructure.Persistence;

public class SqliteFaceDatabase : IFaceDatabase, IDisposable
{
    private readonly ILogger<SqliteFaceDatabase> _logger;
    private readonly SqliteConnection? _connection;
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

-- 7. Device Health
CREATE TABLE IF NOT EXISTS DeviceHealth (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    DeviceId TEXT NOT NULL UNIQUE,
    DeviceType TEXT NOT NULL,
    IsOnline INTEGER NOT NULL,
    Fps REAL NULL,
    Resolution TEXT NULL,
    LastSeenUtc TEXT NOT NULL);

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
    NextAttemptUtc TEXT NULL);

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
    Name TEXT NOT NULL,
    Cnic TEXT NOT NULL,
    Phone TEXT NOT NULL DEFAULT '',
    Organization TEXT NOT NULL DEFAULT '',
    Purpose TEXT NOT NULL DEFAULT '',
    HostName TEXT NOT NULL DEFAULT '',
    HostDepartment TEXT NOT NULL DEFAULT '',
    Destination TEXT NOT NULL DEFAULT '',
    Gate TEXT NOT NULL DEFAULT '',
    Status TEXT NOT NULL DEFAULT 'Expected',
    ValidHours INTEGER NOT NULL DEFAULT 4,
    ExpectedAtUtc TEXT NULL,
    CheckInUtc TEXT NULL,
    CheckOutUtc TEXT NULL,
    ValidUntilUtc TEXT NULL,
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
                    "PRAGMA foreign_keys = ON;";
                cmd.ExecuteNonQuery();
            }

            // Create normalized schema tables
            using (var cmd = _connection.CreateCommand())
            {
                cmd.CommandText = SchemaSql;
                cmd.ExecuteNonQuery();
            }

            SeedInitialData();
            MigrateLegacyData();
            EnsureColumn("AccessLogs", "Category",
                "Category TEXT NOT NULL DEFAULT 'Normal'");
            EnsureColumn("PlateEvents", "Direction",
                "Direction TEXT NOT NULL DEFAULT 'Entry'");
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
            EnsureColumn("AccessLogs", "SnapshotFile",
                "SnapshotFile TEXT NULL");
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
            EnsureColumn("NotificationLog", "Recipients",
                "Recipients TEXT NOT NULL DEFAULT ''");
            EnsureColumn("NotificationLog", "Body",
                "Body TEXT NOT NULL DEFAULT ''");
            EnsureColumn("NotificationLog", "AttemptCount",
                "AttemptCount INTEGER NOT NULL DEFAULT 0");
            EnsureColumn("NotificationLog", "NextAttemptUtc",
                "NextAttemptUtc TEXT NULL");
            RemoveBrokenMigrationArtifacts();
            FixModelDimensionSeed();
            _logger.LogInformation("CampusGuard SQLite Database initialized: {Path}", dbPath);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to initialize SQLite Database at {Path}", dbPath);
            _connection = null;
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

    public IEnumerable<AccessLog> GetRecentAccessLogs(int limit)
    {
        var list = new List<AccessLog>();
        if (_connection == null) return list;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = @"
SELECT Id, TimestampUtc, PersonId, UnknownPersonId, CameraId, Similarity, IsMatch, Direction, LivenessVerified, LivenessScore, Decision, Category, ClipFile, EventClassification, VerificationLevel, RelatedEventId, IsSimulated, SnapshotFile
FROM AccessLogs ORDER BY Id DESC LIMIT $limit;";
            cmd.Parameters.AddWithValue("$limit", limit);

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new AccessLog
                {
                    Id = reader.GetInt32(0),
                    TimestampUtc = DateTime.Parse(reader.GetString(1)),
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
                    SnapshotFile = reader.IsDBNull(17) ? null : reader.GetString(17)
                });
            }
        }
        return list;
    }

    public IEnumerable<AccessLog> GetAccessLogsInRange(DateTime fromUtc, DateTime toUtc)
    {
        var list = new List<AccessLog>();
        if (_connection == null) return list;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = @"
SELECT Id, TimestampUtc, PersonId, UnknownPersonId, CameraId, Similarity, IsMatch, Direction, LivenessVerified, LivenessScore, Decision, Category, ClipFile, EventClassification, VerificationLevel, RelatedEventId, IsSimulated, SnapshotFile
FROM AccessLogs WHERE TimestampUtc >= $from AND TimestampUtc < $to ORDER BY Id DESC;";
            cmd.Parameters.AddWithValue("$from", fromUtc.ToString("o"));
            cmd.Parameters.AddWithValue("$to", toUtc.ToString("o"));

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new AccessLog
                {
                    Id = reader.GetInt32(0),
                    TimestampUtc = DateTime.Parse(reader.GetString(1)),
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
                    SnapshotFile = reader.IsDBNull(17) ? null : reader.GetString(17)
                });
            }
        }
        return list;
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

    // --- Plate Events (ANPR) API ---

    public IEnumerable<PlateEvent> GetPlateEventsInRange(DateTime fromUtc, DateTime toUtc)
    {
        var list = new List<PlateEvent>();
        if (_connection == null) return list;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = @"
SELECT Id, TimestampUtc, PlateText, CameraId, Score, Category, Decision, Direction, ClipFile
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
                    ClipFile = reader.IsDBNull(8) ? null : reader.GetString(8)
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
SELECT Id, TimestampUtc, PlateText, CameraId, Score, Category, Decision, Direction, ClipFile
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
                    ClipFile = reader.IsDBNull(8) ? null : reader.GetString(8)
                });
            }
        }
        return list;
    }

    public int SavePlateEvent(PlateEvent plateEvent)
    {
        if (_connection == null) return -1;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = @"
INSERT INTO PlateEvents (TimestampUtc, PlateText, CameraId, Score, Category, Decision, Direction, ClipFile)
VALUES ($ts, $plate, $cam, $score, $cat, $dec, $dir, $clip);
SELECT last_insert_rowid();";
            cmd.Parameters.AddWithValue("$ts", plateEvent.TimestampUtc.ToString("o"));
            cmd.Parameters.AddWithValue("$plate", plateEvent.PlateText);
            cmd.Parameters.AddWithValue("$cam", plateEvent.CameraId);
            cmd.Parameters.AddWithValue("$score", plateEvent.Score);
            cmd.Parameters.AddWithValue("$cat", plateEvent.Category);
            cmd.Parameters.AddWithValue("$dec", plateEvent.Decision);
            cmd.Parameters.AddWithValue("$dir", plateEvent.Direction);
            cmd.Parameters.AddWithValue("$clip", (object?)plateEvent.ClipFile ?? DBNull.Value);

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
            cmd.CommandText = "SELECT Id, DeviceId, DeviceType, IsOnline, Fps, Resolution, LastSeenUtc FROM DeviceHealth;";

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
                    LastSeenUtc = DateTime.Parse(reader.GetString(6))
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
INSERT INTO DeviceHealth (DeviceId, DeviceType, IsOnline, Fps, Resolution, LastSeenUtc)
VALUES ($devId, $type, $online, $fps, $res, $seen)
ON CONFLICT(DeviceId) DO UPDATE SET
    IsOnline = excluded.IsOnline,
    Fps = excluded.Fps,
    Resolution = excluded.Resolution,
    LastSeenUtc = excluded.LastSeenUtc;";
            
            cmd.Parameters.AddWithValue("$devId", health.DeviceId);
            cmd.Parameters.AddWithValue("$type", health.DeviceType);
            cmd.Parameters.AddWithValue("$online", health.IsOnline ? 1 : 0);
            cmd.Parameters.AddWithValue("$fps", (object?)health.Fps ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$res", (object?)health.Resolution ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$seen", health.LastSeenUtc.ToString("o"));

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

    public int SaveAlert(Alert alert)
    {
        if (_connection == null) return -1;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = @"
INSERT INTO Alerts (TimestampUtc, AlertSource, Message, AlertLevel, IsAcknowledged, AccessLogId)
VALUES ($ts, $src, $msg, $level, $ack, $logId);
SELECT last_insert_rowid();";
            cmd.Parameters.AddWithValue("$ts", alert.TimestampUtc.ToString("o"));
            cmd.Parameters.AddWithValue("$src", alert.AlertSource);
            cmd.Parameters.AddWithValue("$msg", alert.Message);
            cmd.Parameters.AddWithValue("$level", alert.AlertLevel);
            cmd.Parameters.AddWithValue("$ack", alert.IsAcknowledged ? 1 : 0);
            cmd.Parameters.AddWithValue("$logId", (object?)alert.AccessLogId ?? DBNull.Value);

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
            cmd.CommandText = "SELECT Id, TimestampUtc, AlertSource, Message, AlertLevel, IsAcknowledged, AccessLogId FROM Alerts ORDER BY Id DESC LIMIT $limit;";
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
                    AccessLogId = reader.IsDBNull(6) ? null : reader.GetInt32(6)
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

    public IEnumerable<CameraDevice> GetCameras()
    {
        var list = new List<CameraDevice>();
        if (_connection == null) return list;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT Id, Name, Source, Enabled, ShowPreview, Direction, Purpose, OperationalPurpose, IsEntryExitSource, AssociatedAccessPointId, RestrictedAreaId, DoorControllerId FROM Cameras;";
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
                    DoorControllerId = reader.IsDBNull(11) ? "" : reader.GetString(11)
                });
            }
        }
        return list;
    }

    public int SaveCamera(CameraDevice camera)
    {
        if (_connection == null) return 0;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            if (camera.Id > 0)
            {
                cmd.CommandText = @"
                    UPDATE Cameras 
                    SET Name = $name, Source = $source, Enabled = $enabled, ShowPreview = $show, Direction = $dir, Purpose = $pur, OperationalPurpose = $opur, IsEntryExitSource = $eesrc, AssociatedAccessPointId = $assoc, RestrictedAreaId = $raid, DoorControllerId = $door 
                    WHERE Id = $id;";
                cmd.Parameters.AddWithValue("$id", camera.Id);
            }
            else
            {
                cmd.CommandText = @"
                    INSERT INTO Cameras (Name, Source, Enabled, ShowPreview, Direction, Purpose, OperationalPurpose, IsEntryExitSource, AssociatedAccessPointId, RestrictedAreaId, DoorControllerId) 
                    VALUES ($name, $source, $enabled, $show, $dir, $pur, $opur, $eesrc, $assoc, $raid, $door);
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
            using var transaction = _connection.BeginTransaction();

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
            using var transaction = _connection.BeginTransaction();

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
            cmd.CommandText = @"
SELECT Id, TimestampUtc, RuleKey, Subject, Channel, Status, Error, Recipients, Body, AttemptCount, NextAttemptUtc
FROM NotificationLog ORDER BY Id DESC LIMIT $limit;";
            cmd.Parameters.AddWithValue("$limit", limit);

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                list.Add(ReadNotification(reader));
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
            cmd.CommandText = @"
SELECT Id, TimestampUtc, RuleKey, Subject, Channel, Status, Error, Recipients, Body, AttemptCount, NextAttemptUtc
FROM NotificationLog
WHERE Status = 'Pending' AND (NextAttemptUtc IS NULL OR NextAttemptUtc <= $due)
ORDER BY Id LIMIT $limit;";
            cmd.Parameters.AddWithValue("$due", dueUtc.ToString("o"));
            cmd.Parameters.AddWithValue("$limit", limit);

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                list.Add(ReadNotification(reader));
        }
        return list;
    }

    private static NotificationRecord ReadNotification(Microsoft.Data.Sqlite.SqliteDataReader reader) => new()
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
        NextAttemptUtc = reader.IsDBNull(10) ? null : DateTime.Parse(reader.GetString(10))
    };

    public int SaveNotification(NotificationRecord record)
    {
        if (_connection == null) return -1;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = @"
INSERT INTO NotificationLog (TimestampUtc, RuleKey, Subject, Channel, Status, Error, Recipients, Body, AttemptCount, NextAttemptUtc)
VALUES ($ts, $key, $subject, $channel, $status, $error, $recipients, $body, $attempts, $next);
SELECT last_insert_rowid();";
            cmd.Parameters.AddWithValue("$ts", record.TimestampUtc.ToString("o"));
            cmd.Parameters.AddWithValue("$key", record.RuleKey);
            cmd.Parameters.AddWithValue("$subject", record.Subject);
            cmd.Parameters.AddWithValue("$channel", record.Channel);
            cmd.Parameters.AddWithValue("$status", record.Status);
            cmd.Parameters.AddWithValue("$error", (object?)record.Error ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$recipients", record.Recipients ?? "");
            cmd.Parameters.AddWithValue("$body", record.Body ?? "");
            cmd.Parameters.AddWithValue("$attempts", record.AttemptCount);
            cmd.Parameters.AddWithValue("$next", (object?)record.NextAttemptUtc?.ToString("o") ?? DBNull.Value);

            return Convert.ToInt32(cmd.ExecuteScalar());
        }
    }

    public bool UpdateNotificationStatus(NotificationRecord record)
    {
        if (_connection == null) return false;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = @"
UPDATE NotificationLog SET
    Status = $status, Error = $error, AttemptCount = $attempts, NextAttemptUtc = $next
WHERE Id = $id;";
            cmd.Parameters.AddWithValue("$status", record.Status);
            cmd.Parameters.AddWithValue("$error", (object?)record.Error ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$attempts", record.AttemptCount);
            cmd.Parameters.AddWithValue("$next", (object?)record.NextAttemptUtc?.ToString("o") ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$id", record.Id);
            return cmd.ExecuteNonQuery() > 0;
        }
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
            cmd.CommandText = "SELECT Id, FirstSeenUtc, LastSeenUtc, SeenCount, BestSnapshotFile, CameraId, Status, Note, ReviewedBy, ReviewedUtc, EnrolledPersonId FROM UnknownPersons ORDER BY Id DESC LIMIT 1000;";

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
            cmd.CommandText = "SELECT Id, FirstSeenUtc, LastSeenUtc, SeenCount, BestSnapshotFile, CameraId, Status, Note, ReviewedBy, ReviewedUtc, EnrolledPersonId FROM UnknownPersons WHERE Id = $id;";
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
        EnrolledPersonId = reader.IsDBNull(10) ? null : reader.GetInt32(10)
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

    public IEnumerable<Visitor> GetVisitors()
    {
        var list = new List<Visitor>();
        if (_connection == null) return list;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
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
                    ExpectedAtUtc = reader.IsDBNull(13) ? null : DateTime.Parse(reader.GetString(13)),
                    CheckInUtc = reader.IsDBNull(14) ? null : DateTime.Parse(reader.GetString(14)),
                    CheckOutUtc = reader.IsDBNull(15) ? null : DateTime.Parse(reader.GetString(15)),
                    ValidUntilUtc = reader.IsDBNull(16) ? null : DateTime.Parse(reader.GetString(16)),
                    CreatedUtc = DateTime.Parse(reader.GetString(17))
                });
            }
        }
        return list;
    }

    public int SaveVisitor(Visitor visitor)
    {
        if (_connection == null) return -1;

        lock (_sync)
        {
            using var cmd = _connection.CreateCommand();
            if (visitor.Id <= 0)
            {
                cmd.CommandText = @"
INSERT INTO Visitors (PassId, Name, Cnic, Phone, Organization, Purpose, HostName, HostDepartment, Destination, Gate, Status, ValidHours, ExpectedAtUtc, CheckInUtc, CheckOutUtc, ValidUntilUtc, CreatedUtc)
VALUES ($pass, $name, $cnic, $phone, $org, $purpose, $host, $hostDept, $dest, $gate, $status, $hours, $expected, $checkin, $checkout, $validUntil, $created);
SELECT last_insert_rowid();";
                cmd.Parameters.AddWithValue("$created", visitor.CreatedUtc.ToString("o"));
            }
            else
            {
                cmd.CommandText = @"
UPDATE Visitors SET
    PassId = $pass, Name = $name, Cnic = $cnic, Phone = $phone,
    Organization = $org, Purpose = $purpose, HostName = $host,
    HostDepartment = $hostDept, Destination = $dest, Gate = $gate,
    Status = $status, ValidHours = $hours, ExpectedAtUtc = $expected,
    CheckInUtc = $checkin, CheckOutUtc = $checkout, ValidUntilUtc = $validUntil
WHERE Id = $id;
SELECT $id;";
                cmd.Parameters.AddWithValue("$id", visitor.Id);
            }

            cmd.Parameters.AddWithValue("$pass", visitor.PassId);
            cmd.Parameters.AddWithValue("$name", visitor.Name);
            cmd.Parameters.AddWithValue("$cnic", visitor.Cnic);
            cmd.Parameters.AddWithValue("$phone", visitor.Phone ?? "");
            cmd.Parameters.AddWithValue("$org", visitor.Organization ?? "");
            cmd.Parameters.AddWithValue("$purpose", visitor.Purpose ?? "");
            cmd.Parameters.AddWithValue("$host", visitor.HostName ?? "");
            cmd.Parameters.AddWithValue("$hostDept", visitor.HostDepartment ?? "");
            cmd.Parameters.AddWithValue("$dest", visitor.Destination ?? "");
            cmd.Parameters.AddWithValue("$gate", visitor.Gate ?? "");
            cmd.Parameters.AddWithValue("$status", visitor.Status);
            cmd.Parameters.AddWithValue("$hours", visitor.ValidHours);
            cmd.Parameters.AddWithValue("$expected", (object?)visitor.ExpectedAtUtc?.ToString("o") ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$checkin", (object?)visitor.CheckInUtc?.ToString("o") ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$checkout", (object?)visitor.CheckOutUtc?.ToString("o") ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$validUntil", (object?)visitor.ValidUntilUtc?.ToString("o") ?? DBNull.Value);

            return Convert.ToInt32(cmd.ExecuteScalar());
        }
    }

    public int SaveAuditEntry(AuditEntry entry)
    {
        if (_connection == null) return -1;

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


