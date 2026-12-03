using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;

namespace CampusGuard.Infrastructure.Persistence;

/// <summary>
/// Shared SQL for both durable providers. Call Save within a write transaction:
/// SQLite BEGIN IMMEDIATE; PostgreSQL locks only the camera/category key.
/// No process-local cache or timer. Indexed history is also the durable cursor.
/// </summary>
internal static class ObservationAlertStore
{
    private const string Schema = @"
CREATE TABLE IF NOT EXISTS ObservationAlertGroups (
    AlertId INTEGER PRIMARY KEY REFERENCES Alerts(Id) ON DELETE CASCADE,
    CameraId TEXT NOT NULL,
    CameraKey TEXT NOT NULL,
    Category TEXT NOT NULL,
    OpenedUtc {TIME} NOT NULL,
    FirstObservedUtc {TIME} NOT NULL,
    LatestObservedUtc {TIME} NOT NULL,
    ObservationCount INTEGER NOT NULL);
CREATE INDEX IF NOT EXISTS IX_ObservationAlertGroups_CameraCategory
    ON ObservationAlertGroups(CameraKey, Category, AlertId DESC);
CREATE TABLE IF NOT EXISTS ObservationAlertMembers (
    AccessLogId INTEGER PRIMARY KEY REFERENCES AccessLogs(Id),
    AlertId INTEGER NOT NULL REFERENCES ObservationAlertGroups(AlertId) ON DELETE CASCADE);
CREATE INDEX IF NOT EXISTS IX_ObservationAlertMembers_Alert
    ON ObservationAlertMembers(AlertId, AccessLogId);
";
    internal static readonly string SqliteSchema = Schema.Replace("{TIME}", "TEXT");
    internal static readonly string PostgreSqlSchema = Schema.Replace("{TIME}", "TIMESTAMPTZ");

    internal static ObservationAlertAdmission Save(DbConnection connection, DbTransaction tx,
        Alert alert, string category, TimeProvider clock, string? cameraRuntimeKey, bool postgres, string? frozenCameraKey = null)
    {
        if (category is not (ObservationAlertPolicy.Unknown or ObservationAlertPolicy.Review) ||
            alert.AccessLogId is not > 0)
            throw new ArgumentException("A persisted Unknown/Review observation is required.");

        using (var validate = Command(connection, tx,
            "SELECT CameraId, PersonId, IsMatch, Category, EventClassification, IsSimulated FROM AccessLogs WHERE Id=@id;",
            ("id", alert.AccessLogId.Value)))
        using (var reader = validate.ExecuteReader())
        {
            if (!reader.Read() || Convert.ToBoolean(reader.GetValue(5)) || reader.GetString(0) != alert.AlertSource ||
                ObservationAlertPolicy.CategoryFor(new AccessLog {
                    PersonId = reader.IsDBNull(1) ? null : reader.GetInt32(1),
                    IsMatch = Convert.ToBoolean(reader.GetValue(2)), Category = reader.GetString(3),
                    EventClassification = reader.GetString(4) }) != category)
                throw new ArgumentException("The persisted observation does not match the alert category/camera.");
        }
        string cameraKey = frozenCameraKey ?? ObservationAlertPolicy.CameraKey(alert.AlertSource, cameraRuntimeKey);
        if (postgres)
        {
            using var gate = Command(connection, tx,
                "SELECT pg_advisory_xact_lock(hashtextextended(@key, 0));",
                ("key", JsonSerializer.Serialize(new[] { "ObservationAlert", cameraKey, category })));
            gate.ExecuteNonQuery();
        }
        // Re-admitting the same event cannot count it twice or re-notify.
        using (var duplicate = Command(connection, tx,
            "SELECT AlertId FROM ObservationAlertMembers WHERE AccessLogId=@id;", ("id", alert.AccessLogId.Value)))
        {
            object? id = duplicate.ExecuteScalar();
            if (id is not null and not DBNull)
            {
                int existing = Convert.ToInt32(id);
                IncidentGroupEvidenceStore.LockGroup(connection, tx, existing, postgres);
                IncidentGroupEvidenceStore.Synchronize(connection, tx, existing, postgres, alert.AccessLogId);
                return new(existing, false);
            }
        }
        // Read time AFTER obtaining the cross-instance admission lock. Backward
        // clock movement stays in the current group until its deadline is reached.
        DateTime now = clock.GetUtcNow().UtcDateTime;
        ObservationAlertGroup? group;
        using (var find = Command(connection, tx,
            "SELECT AlertId, CameraId, Category, OpenedUtc, FirstObservedUtc, LatestObservedUtc, ObservationCount, CameraKey " +
            "FROM ObservationAlertGroups WHERE CameraKey=@camera AND Category=@category ORDER BY AlertId DESC LIMIT 1;",
            ("camera", cameraKey), ("category", category)))
        using (var reader = find.ExecuteReader()) group = reader.Read() ? ReadGroup(reader) : null;

        bool created = group == null || now - group.OpenedUtc >= ObservationAlertPolicy.Window;
        int alertId;
        if (created)
        {
            using var insert = Command(connection, tx,
                "INSERT INTO Alerts (TimestampUtc, AlertSource, Message, AlertLevel, IsAcknowledged, AccessLogId) " +
                "VALUES (@ts,@src,@msg,@level,@ack,@logId) RETURNING Id;",
                ("ts", Time(alert.TimestampUtc, postgres)), ("src", alert.AlertSource), ("msg", alert.Message),
                ("level", alert.AlertLevel), ("ack", postgres ? (object)false : 0), ("logId", alert.AccessLogId.Value));
            alertId = Convert.ToInt32(insert.ExecuteScalar());
            using var metadata = Command(connection, tx,
                "INSERT INTO ObservationAlertGroups (AlertId,CameraId,CameraKey,Category,OpenedUtc,FirstObservedUtc,LatestObservedUtc,ObservationCount) " +
                "VALUES (@id,@camera,@key,@category,@opened,@first,@last,1);",
                ("id", alertId), ("camera", alert.AlertSource), ("key", cameraKey), ("category", category),
                ("opened", Time(now, postgres)), ("first", Time(alert.TimestampUtc, postgres)),
                ("last", Time(alert.TimestampUtc, postgres)));
            metadata.ExecuteNonQuery();
            var notification = ObservationAlertPolicy.Notification(alert, category, now, alertId);
            using var notify = Command(connection, tx,
                "INSERT INTO NotificationLog (TimestampUtc,RuleKey,Subject,Channel,Status,Body) " +
                "VALUES (@ts,@rule,@subject,'System','Sent',@body);",
                ("ts", Time(now, postgres)), ("rule", notification.RuleKey),
                ("subject", notification.Subject), ("body", notification.Body));
            notify.ExecuteNonQuery();
        }
        else
        {
            alertId = group!.AlertId;
            using var update = Command(connection, tx,
                "UPDATE ObservationAlertGroups SET ObservationCount=ObservationCount+1, " +
                "FirstObservedUtc=@first, LatestObservedUtc=@last WHERE AlertId=@id;",
                ("first", Time(alert.TimestampUtc < group.FirstObservedUtc ? alert.TimestampUtc : group.FirstObservedUtc, postgres)),
                ("last", Time(alert.TimestampUtc > group.LatestObservedUtc ? alert.TimestampUtc : group.LatestObservedUtc, postgres)),
                ("id", alertId));
            update.ExecuteNonQuery();
        }
        using var member = Command(connection, tx,
            "INSERT INTO ObservationAlertMembers (AccessLogId,AlertId) VALUES (@log,@alert);",
            ("log", alert.AccessLogId.Value), ("alert", alertId));
        member.ExecuteNonQuery();
        IncidentGroupEvidenceStore.Synchronize(connection, tx, alertId, postgres, alert.AccessLogId);
        return new(alertId, created);
    }

    internal static ObservationAlertGroup? GetGroup(DbConnection connection, int alertId)
    {
        using var cmd = Command(connection, null,
            "SELECT AlertId,CameraId,Category,OpenedUtc,FirstObservedUtc,LatestObservedUtc,ObservationCount,CameraKey " +
            "FROM ObservationAlertGroups WHERE AlertId=@id;", ("id", alertId));
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? ReadGroup(reader) : null;
    }

    internal static IReadOnlyList<AlertObservation> GetObservations(DbConnection connection, int alertId, int offset, int limit)
    {
        using var cmd = Command(connection, null,
            "SELECT l.Id,l.TimestampUtc,l.SnapshotFile,l.UnknownPersonId,l.Category,l.Decision,l.ClipFile " +
            "FROM ObservationAlertMembers m JOIN AccessLogs l ON l.Id=m.AccessLogId " +
            "WHERE m.AlertId=@id ORDER BY m.AccessLogId LIMIT @limit OFFSET @offset;",
            ("id", alertId), ("offset", Math.Max(0, offset)), ("limit", Math.Clamp(limit, 1, 100)));
        var result = new List<AlertObservation>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) result.Add(new(reader.GetInt32(0), ReadTime(reader, 1),
            reader.IsDBNull(2) ? null : reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetInt32(3),
            reader.GetString(4), reader.GetString(5), reader.IsDBNull(6) ? null : reader.GetString(6)));
        return result;
    }

    private static ObservationAlertGroup ReadGroup(DbDataReader r) => new(r.GetInt32(0), r.GetString(1), r.GetString(2),
        ReadTime(r, 3), ReadTime(r, 4), ReadTime(r, 5), r.GetInt32(6), r.GetString(7));
    internal static DateTime ReadTime(DbDataReader r, int index) => r.GetValue(index) is DateTime dt ? dt
        : DateTime.Parse(r.GetString(index), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
    internal static object Time(DateTime dt, bool postgres) => postgres ? dt.ToUniversalTime() : dt.ToUniversalTime().ToString("o");
    internal static DbCommand Command(DbConnection c, DbTransaction? tx, string sql, params (string Name, object Value)[] values)
    {
        var cmd = c.CreateCommand(); cmd.Transaction = tx; cmd.CommandText = sql;
        foreach (var (name, value) in values)
        {
            var parameter = cmd.CreateParameter(); parameter.ParameterName = "@" + name; parameter.Value = value;
            cmd.Parameters.Add(parameter);
        }
        return cmd;
    }
}
