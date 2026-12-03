using System.Globalization;
using CampusGuard.Web.Configuration;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;

namespace CampusGuard.Web.Services;

public record EventRow(
    long Id,
    DateTime LocalTime,
    string PersonName,
    string Category,
    double Similarity,
    string CameraName,
    bool IsMatch,
    string? ClipFile);

public record PersonRow(
    string Name,
    string Category,
    int Templates,
    int TotalEvents,
    DateTime? LastSeenLocal);

public record SnapshotFile(string FileName, DateTime LocalTime);

public record AttendanceRow(
    string Name,
    string Category,
    bool Present,
    DateTime? FirstLocal,
    DateTime? LastLocal,
    int Events,
    int DaysThisMonth);

public record DashboardStats(
    int EventsToday,
    int KnownToday,
    int UnknownToday,
    int BlacklistToday,
    int Persons,
    int Templates);

/// <summary>
/// Read-only access to the worker's SQLite database (CampusGuard
/// schema: AccessLogs + Persons + FaceProfiles/FaceEmbeddings). A new
/// read-only connection per call - the worker owns the write side (WAL
/// keeps readers non-blocking). Every method fails soft when the
/// database does not exist yet, so the dashboard can start before the
/// worker's first run.
/// </summary>
public class EventsRepository
{
    private readonly DashboardSettings _settings;

    public EventsRepository(IOptions<DashboardSettings> options)
    {
        _settings = options.Value;
    }

    public bool DatabaseExists => File.Exists(_settings.DatabasePath);

    public string DatabasePath => _settings.DatabasePath;

    // ------------------------------------------------------------------
    // Live events
    // ------------------------------------------------------------------

    public List<EventRow> GetRecentEvents(int limit = 50)
    {
        var rows = new List<EventRow>();

        if (!DatabaseExists)
            return rows;

        try
        {
            using var connection = Open();
            using var cmd = connection.CreateCommand();

            cmd.CommandText = @"
SELECT a.Id, a.TimestampUtc, COALESCE(p.Name, 'Unknown'),
       a.Category, a.Similarity, a.CameraId, a.IsMatch, a.ClipFile
FROM AccessLogs a
LEFT JOIN Persons p ON p.Id = a.PersonId
WHERE a.IsSimulated = 0
ORDER BY a.Id DESC
LIMIT $limit;";
            cmd.Parameters.AddWithValue("$limit", limit);

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                rows.Add(new EventRow(
                    reader.GetInt64(0),
                    ToLocal(reader.GetString(1)),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.GetDouble(4),
                    reader.GetString(5),
                    reader.GetInt32(6) != 0,
                    reader.IsDBNull(7) ? null : reader.GetString(7)));
            }
        }
        catch (SqliteException)
        {
            // Worker may be mid-migration; show what we can next refresh.
        }

        return rows;
    }

    // ------------------------------------------------------------------
    // Dashboard stats
    // ------------------------------------------------------------------

    public DashboardStats GetStats()
    {
        if (!DatabaseExists)
            return new DashboardStats(0, 0, 0, 0, 0, 0);

        var (fromUtc, toUtc) = LocalDayUtcRange(DateTime.Today);

        try
        {
            using var connection = Open();
            using var cmd = connection.CreateCommand();

            cmd.CommandText = @"
SELECT
  (SELECT COUNT(*) FROM AccessLogs
     WHERE TimestampUtc >= $from AND TimestampUtc < $to AND IsSimulated = 0),
  (SELECT COUNT(*) FROM AccessLogs
     WHERE TimestampUtc >= $from AND TimestampUtc < $to AND IsMatch = 1 AND IsSimulated = 0),
  (SELECT COUNT(*) FROM AccessLogs
     WHERE TimestampUtc >= $from AND TimestampUtc < $to AND IsMatch = 0 AND IsSimulated = 0),
  (SELECT COUNT(*) FROM AccessLogs
     WHERE TimestampUtc >= $from AND TimestampUtc < $to
       AND IsMatch = 1 AND Category = 'Blacklist' AND IsSimulated = 0),
  (SELECT COUNT(*) FROM Persons),
  (SELECT COUNT(*) FROM FaceEmbeddings);";
            cmd.Parameters.AddWithValue("$from", fromUtc);
            cmd.Parameters.AddWithValue("$to", toUtc);

            using var reader = cmd.ExecuteReader();

            if (reader.Read())
            {
                return new DashboardStats(
                    reader.GetInt32(0),
                    reader.GetInt32(1),
                    reader.GetInt32(2),
                    reader.GetInt32(3),
                    reader.GetInt32(4),
                    reader.GetInt32(5));
            }
        }
        catch (SqliteException)
        {
        }

        return new DashboardStats(0, 0, 0, 0, 0, 0);
    }

    // ------------------------------------------------------------------
    // Persons
    // ------------------------------------------------------------------

    public List<PersonRow> GetPersons()
    {
        var rows = new List<PersonRow>();

        if (!DatabaseExists)
            return rows;

        try
        {
            using var connection = Open();
            using var cmd = connection.CreateCommand();

            cmd.CommandText = @"
SELECT p.Name,
       COALESCE((SELECT a.Category FROM AccessLogs a
                 WHERE a.PersonId = p.Id AND a.IsMatch = 1 AND a.IsSimulated = 0
                 ORDER BY a.Id DESC LIMIT 1), 'Normal'),
       (SELECT COUNT(*) FROM FaceEmbeddings e
          JOIN FaceProfiles f ON f.Id = e.ProfileId
        WHERE f.PersonId = p.Id),
       (SELECT COUNT(*) FROM AccessLogs a
        WHERE a.PersonId = p.Id AND a.IsMatch = 1 AND a.IsSimulated = 0),
       (SELECT MAX(a.TimestampUtc) FROM AccessLogs a
        WHERE a.PersonId = p.Id AND a.IsMatch = 1 AND a.IsSimulated = 0)
FROM Persons p
ORDER BY p.Name;";

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                rows.Add(new PersonRow(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetInt32(2),
                    reader.GetInt32(3),
                    reader.IsDBNull(4) ? null : ToLocal(reader.GetString(4))));
            }
        }
        catch (SqliteException)
        {
        }

        return rows;
    }

    // ------------------------------------------------------------------
    // Attendance (one local day)
    // ------------------------------------------------------------------

    public List<AttendanceRow> GetAttendance(DateTime localDay)
    {
        var rows = new List<AttendanceRow>();

        if (!DatabaseExists)
            return rows;

        var (fromUtc, toUtc) = LocalDayUtcRange(localDay.Date);

        var monthStart = new DateTime(localDay.Year, localDay.Month, 1);
        var monthEnd = monthStart.AddMonths(1);
        var (monthFromUtc, _) = LocalDayUtcRange(monthStart);
        var (monthToUtc, _) = LocalDayUtcRange(monthEnd);

        try
        {
            using var connection = Open();
            using var cmd = connection.CreateCommand();

            // P2b: presence = granted formal ACCESS transactions only
            // (mirrors AttendanceRules - this raw-SQL path must never
            // disagree with the Attendance page). FirstIn/LastOut are
            // direction-aware; camera observations are excluded, and
            // legacy rows (classification default 'Observation') cannot
            // inflate the export.
            cmd.CommandText = @"
SELECT p.Name,
       COALESCE((SELECT a.Category FROM AccessLogs a
                 WHERE a.PersonId = p.Id AND a.IsMatch = 1 AND a.IsSimulated = 0
                 ORDER BY a.Id DESC LIMIT 1), 'Normal'),
       (SELECT MIN(a.TimestampUtc) FROM AccessLogs a
        WHERE a.PersonId = p.Id
          AND a.EventClassification = 'Access' AND a.Decision = 'Grant'
          AND a.IsSimulated = 0
          AND a.Direction = 'Entry'
          AND a.TimestampUtc >= $from AND a.TimestampUtc < $to),
       (SELECT MAX(a.TimestampUtc) FROM AccessLogs a
        WHERE a.PersonId = p.Id
          AND a.EventClassification = 'Access' AND a.Decision = 'Grant'
          AND a.IsSimulated = 0
          AND a.Direction = 'Exit'
          AND a.TimestampUtc >= $from AND a.TimestampUtc < $to),
       (SELECT COUNT(*) FROM AccessLogs a
        WHERE a.PersonId = p.Id
          AND a.EventClassification = 'Access' AND a.Decision = 'Grant'
          AND a.IsSimulated = 0
          AND a.TimestampUtc >= $from AND a.TimestampUtc < $to),
       (SELECT COUNT(DISTINCT date(a.TimestampUtc, 'localtime')) FROM AccessLogs a
        WHERE a.PersonId = p.Id
          AND a.EventClassification = 'Access' AND a.Decision = 'Grant'
          AND a.IsSimulated = 0
          AND a.TimestampUtc >= $monthFrom AND a.TimestampUtc < $monthTo)
FROM Persons p
ORDER BY p.Name;";
            cmd.Parameters.AddWithValue("$from", fromUtc);
            cmd.Parameters.AddWithValue("$to", toUtc);
            cmd.Parameters.AddWithValue("$monthFrom", monthFromUtc);
            cmd.Parameters.AddWithValue("$monthTo", monthToUtc);

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                DateTime? first = reader.IsDBNull(2) ? null : ToLocal(reader.GetString(2));
                DateTime? last = reader.IsDBNull(3) ? null : ToLocal(reader.GetString(3));
                int events = reader.GetInt32(4);

                rows.Add(new AttendanceRow(
                    reader.GetString(0),
                    reader.GetString(1),
                    events > 0,
                    first,
                    last,
                    events,
                    reader.GetInt32(5)));
            }
        }
        catch (SqliteException)
        {
        }

        return rows;
    }

    // ------------------------------------------------------------------
    // Unknown-face snapshots (folder-based, unchanged behavior)
    // ------------------------------------------------------------------

    public List<SnapshotFile> GetUnknownSnapshots(int limit = 30)
    {
        var results = new List<SnapshotFile>();

        string dir = _settings.ResolveSnapshotsPath();

        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
            return results;

        try
        {
            var files = Directory.GetFiles(dir, "unknown_*.jpg")
                .Select(f => new FileInfo(f))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .Take(limit);

            foreach (var file in files)
            {
                results.Add(new SnapshotFile(
                    file.Name,
                    file.LastWriteTime));
            }
        }
        catch (IOException)
        {
        }

        return results;
    }

    // ------------------------------------------------------------------
    // Helpers
    // ------------------------------------------------------------------

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(
            $"Data Source={_settings.DatabasePath};Mode=ReadOnly;Cache=Shared");
        connection.Open();
        return connection;
    }

    private static DateTime ToLocal(string utcIso)
    {
        return DateTime
            .Parse(utcIso, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)
            .ToLocalTime();
    }

    /// <summary>
    /// UTC ISO-8601 bounds of one LOCAL calendar day, so "today" on the
    /// dashboard means today in Pakistan, not today in UTC.
    /// </summary>
    private static (string FromUtc, string ToUtc) LocalDayUtcRange(DateTime localDate)
    {
        var from = DateTime.SpecifyKind(localDate.Date, DateTimeKind.Local).ToUniversalTime();
        var to = from.AddDays(1);
        return (from.ToString("o"), to.ToString("o"));
    }
}
